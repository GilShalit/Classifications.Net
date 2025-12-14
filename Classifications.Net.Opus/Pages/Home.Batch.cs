using Classifications.Net.Opus.Helpers;
using Classifications.Net.Opus.Models;
using Classifications.Net.Opus.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Text.Json;

namespace Classifications.Net.Opus.Pages;

/// <summary>
/// Partial class containing batch processing functionality for Home page
/// </summary>
public partial class Home
{
    [Inject] private IBatchAnalyzerService BatchAnalyzerService { get; set; } = default!;

    // Batch processing state
    private BatchProcessingState? batchState;
    private DotNetObjectReference<Home>? dotNetRef;
    private Dictionary<string, DriveFile>? currentBatchFileMap;
    private BatchTimeoutHandler? batchTimeoutHandler;
    private CancellationTokenSource? chunkCancellationTokenSource;

    // Retry configuration for rate limiting
    private const int MaxChunkRetries = 5;
    private const int InitialRetryDelayMs = 2000; // 2 seconds
    private const int MaxRetryDelayMs = 60000; // 60 seconds
    private const int BaseChunkDelayMs = 1000; // 1 second base delay between chunks

    /// <summary>
    /// Start batch processing mode - routes to chunk-based or legacy based on settings
    /// </summary>
    private async Task StartBatchAnalysis(bool isRetry = false)
    {
        // Use chunk-based processing by default (avoids GAS 6-minute timeout)
        await StartChunkBasedBatchAnalysis(isRetry);
    }

    /// <summary>
    /// Start chunk-based batch analysis where each chunk is processed in a separate GAS call
    /// This avoids the 6-minute GAS execution time limit by processing chunks independently
    /// </summary>
    private async Task StartChunkBasedBatchAnalysis(bool isRetry = false)
    {
        InitializeAnalysisRun();
        chunkCancellationTokenSource = new CancellationTokenSource();

        var files = await PrepareFilesForBatchAsync(isRetry);
        if (files == null) return;

        var validFiles = ValidateAndFilterBatchFiles(files, isRetry);
        if (validFiles == null) return;

        try
        {
            var prompt = GetAnalysisPrompt();
            currentBatchFileMap = validFiles.ToDictionary(f => f.Id, f => f);
            
            // Calculate chunks
            const int chunkSize = 10;
            var chunks = validFiles
                .Select((file, index) => new { file, index })
                .GroupBy(x => x.index / chunkSize)
                .Select(g => g.Select(x => x.file).ToList())
                .ToList();

            // Initialize batch state for chunk-based processing
            batchState = CreateChunkBasedBatchState(validFiles.Count, chunks.Count);
            
            currentFileName = "Creating context cache...";
            StateHasChanged();

            // Create context cache using the chunk-based GAS script
            var cacheResponse = await CreateChunkContextCacheAsync(prompt);
            if (cacheResponse == null)
            {
                // Continue without cache if creation failed
                Console.WriteLine("Proceeding without Gemini context cache");
            }
            else
            {
                batchState.GeminiCacheName = cacheResponse.GeminiCacheName;
                batchState.UsesGeminiCache = cacheResponse.UsesGeminiCache;
            }

            StartBatchTimeoutTimer();

            // Adaptive delay between chunks - increases if rate limiting is encountered
            int currentChunkDelayMs = BaseChunkDelayMs;

            // Process chunks sequentially
            for (int i = 0; i < chunks.Count; i++)
            {
                if (chunkCancellationTokenSource?.Token.IsCancellationRequested == true)
                {
                    Console.WriteLine("Chunk processing cancelled");
                    break;
                }

                var chunk = chunks[i];
                batchState.CurrentChunkIndex = i;
                batchState.CurrentChunkStartedAt = DateTime.UtcNow;
                
                currentFileName = $"Processing chunk {i + 1}/{chunks.Count} ({chunk.Count} files)...";
                StateHasChanged();

                var (chunkResponse, wasRateLimited) = await ProcessSingleChunkWithRateLimitInfoAsync(
                    chunk, 
                    prompt, 
                    batchState.GeminiCacheName, 
                    i, 
                    chunks.Count);

                if (chunkResponse == null)
                {
                    // Critical error processing chunk
                    batchState.ErrorMessage = $"Failed to process chunk {i + 1}";
                    break;
                }

                // If rate limiting was encountered, increase delay for subsequent chunks
                if (wasRateLimited)
                {
                    currentChunkDelayMs = Math.Min(currentChunkDelayMs * 2, MaxRetryDelayMs / 2);
                    Console.WriteLine($"Rate limiting detected, increasing inter-chunk delay to {currentChunkDelayMs}ms");
                }

                // Parse and accumulate results
                var (chunkResults, chunkErrors) = BatchAnalyzerService.ParseChunkResults(
                    chunkResponse, 
                    currentBatchFileMap);

                results.AddRange(chunkResults);
                errors.AddRange(chunkErrors);

                // Update batch state
                batchState.CompletedFiles += chunkResponse.CompletedFiles;
                batchState.FailedFiles += chunkResponse.FailedFiles;
                batchState.LastChunkProcessingTimeMs = chunkResponse.ProcessingTimeMs;
                
                // Update progress tracking
                processedCount = batchState.CompletedFiles;
                elapsedTime = DateTime.UtcNow - (runStartTime ?? DateTime.UtcNow);

                // Add to file progress list
                foreach (var result in chunkResults)
                {
                    fileProgressList.Add(new FileProgress(result.FileName, null, true, false));
                }
                foreach (var error in chunkErrors)
                {
                    fileProgressList.Add(new FileProgress(error.FileName, null, false, false));
                }

                StateHasChanged();

                // Delay between chunks to avoid rate limiting (adaptive based on rate limit encounters)
                if (i < chunks.Count - 1)
                {
                    await Task.Delay(currentChunkDelayMs, chunkCancellationTokenSource?.Token ?? CancellationToken.None);
                }
            }

            // Cleanup context cache
            await CleanupChunkContextCacheAsync();

            // Finalize
            StopBatchTimeoutTimer();
            ResetBatchState();
            FinalizeAnalysisRun();
            StateHasChanged();
        }
        catch (OperationCanceledException)
        {
            authError = "Batch processing was cancelled";
            await CleanupChunkContextCacheAsync();
            StopBatchTimeoutTimer();
            ResetBatchState();
            isProcessing = false;
            StateHasChanged();
        }
        catch (Exception ex)
        {
            HandleBatchError($"Chunk-based batch analysis failed: {ex.Message}");
            await CleanupChunkContextCacheAsync();
        }
        finally
        {
            chunkCancellationTokenSource?.Dispose();
            chunkCancellationTokenSource = null;
        }
    }

    /// <summary>
    /// Creates a context cache using the chunk-based GAS script
    /// </summary>
    private async Task<ChunkContextCacheResponse?> CreateChunkContextCacheAsync(string prompt)
    {
        if (!settings.UseContextCaching)
            return null;

        try
        {
            var cacheResponse = await BatchAnalyzerService.CreateChunkContextCacheAsync(
                prompt,
                settings.GeminiApiKey,
                settings.GeminiModel,
                settings.GoogleAppsScriptBatchUrl,
                settings.ContextCacheTtlSeconds);

            if (!cacheResponse.Success)
            {
                Console.WriteLine($"Chunk context cache creation failed: {cacheResponse.Error}");
                return null;
            }

            Console.WriteLine($"Created Gemini context cache: {cacheResponse.GeminiCacheName}");
            return cacheResponse;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Exception creating chunk context cache: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Processes a single chunk of files with exponential backoff retry for rate limiting.
    /// Returns the response and whether rate limiting was encountered.
    /// </summary>
    private async Task<(ChunkProcessingResponse? Response, bool WasRateLimited)> ProcessSingleChunkWithRateLimitInfoAsync(
        List<DriveFile> chunkFiles,
        string prompt,
        string? geminiCacheName,
        int chunkIndex,
        int totalChunks)
    {
        int attempt = 0;
        int delayMs = InitialRetryDelayMs;
        bool wasRateLimited = false;

        while (attempt < MaxChunkRetries)
        {
            if (chunkCancellationTokenSource?.Token.IsCancellationRequested == true)
            {
                return (new ChunkProcessingResponse
                {
                    Success = false,
                    ChunkIndex = chunkIndex,
                    TotalChunks = totalChunks,
                    FilesInChunk = chunkFiles.Count,
                    FailedFiles = chunkFiles.Count,
                    Errors = chunkFiles.Select(f => new BatchFileError
                    {
                        FileId = f.Id,
                        FileName = f.Name,
                        Error = "Processing cancelled"
                    }).ToList(),
                    Error = "Processing cancelled"
                }, wasRateLimited);
            }

            try
            {
                var response = await BatchAnalyzerService.ProcessChunkAsync(
                    chunkFiles,
                    AuthService.CurrentToken!.AccessToken,
                    settings.GeminiApiKey,
                    settings.GeminiModel,
                    settings.GoogleAppsScriptBatchUrl,
                    geminiCacheName,
                    geminiCacheName == null ? prompt : null, // Only send prompt if no cache
                    chunkIndex,
                    totalChunks);

                // Check if this is a rate limit error (429)
                if (!response.Success && IsRateLimitError(response))
                {
                    wasRateLimited = true;
                    attempt++;
                    if (attempt < MaxChunkRetries)
                    {
                        Console.WriteLine($"Rate limit hit for chunk {chunkIndex + 1}, attempt {attempt}/{MaxChunkRetries}. Waiting {delayMs}ms before retry...");
                        currentFileName = $"Rate limited - waiting {delayMs / 1000}s before retry (attempt {attempt}/{MaxChunkRetries})...";
                        StateHasChanged();

                        await Task.Delay(delayMs, chunkCancellationTokenSource?.Token ?? CancellationToken.None);
                        
                        // Exponential backoff with jitter
                        delayMs = Math.Min(delayMs * 2, MaxRetryDelayMs);
                        delayMs += Random.Shared.Next(0, 1000); // Add jitter
                        continue;
                    }
                    else
                    {
                        Console.WriteLine($"Chunk {chunkIndex + 1} failed after {MaxChunkRetries} retry attempts due to rate limiting");
                    }
                }

                // Handle non-rate-limit errors or successful response
                if (!response.Success && !string.IsNullOrEmpty(response.Error))
                {
                    Console.WriteLine($"Chunk {chunkIndex + 1} processing error: {response.Error}");
                    
                    // Still return the response - it may have partial results
                    if (response.Results.Count == 0 && response.Errors.Count == 0)
                    {
                        // Complete failure - add errors for all files in chunk
                        foreach (var file in chunkFiles)
                        {
                            response.Errors.Add(new BatchFileError
                            {
                                FileId = file.Id,
                                FileName = file.Name,
                                Error = response.Error ?? "Unknown chunk processing error"
                            });
                        }
                        response.FailedFiles = chunkFiles.Count;
                    }
                }

                return (response, wasRateLimited);
            }
            catch (OperationCanceledException)
            {
                throw; // Let cancellation propagate
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception processing chunk {chunkIndex + 1}: {ex.Message}");
                
                // Return a failed response with all files as errors
                return (new ChunkProcessingResponse
                {
                    Success = false,
                    ChunkIndex = chunkIndex,
                    TotalChunks = totalChunks,
                    FilesInChunk = chunkFiles.Count,
                    FailedFiles = chunkFiles.Count,
                    Errors = chunkFiles.Select(f => new BatchFileError
                    {
                        FileId = f.Id,
                        FileName = f.Name,
                        Error = ex.Message
                    }).ToList(),
                    Error = ex.Message
                }, wasRateLimited);
            }
        }

        // Should not reach here, but return failure if we do
        return (new ChunkProcessingResponse
        {
            Success = false,
            ChunkIndex = chunkIndex,
            TotalChunks = totalChunks,
            FilesInChunk = chunkFiles.Count,
            FailedFiles = chunkFiles.Count,
            Errors = chunkFiles.Select(f => new BatchFileError
            {
                FileId = f.Id,
                FileName = f.Name,
                Error = "Max retries exceeded due to rate limiting"
            }).ToList(),
            Error = "Max retries exceeded due to rate limiting"
        }, wasRateLimited);
    }

    /// <summary>
    /// Processes a single chunk of files with exponential backoff retry for rate limiting
    /// </summary>
    private async Task<ChunkProcessingResponse?> ProcessSingleChunkAsync(
        List<DriveFile> chunkFiles,
        string prompt,
        string? geminiCacheName,
        int chunkIndex,
        int totalChunks)
    {
        var (response, _) = await ProcessSingleChunkWithRateLimitInfoAsync(
            chunkFiles, prompt, geminiCacheName, chunkIndex, totalChunks);
        return response;
    }

    /// <summary>
    /// Checks if the chunk response error indicates a rate limit (429) error
    /// </summary>
    private static bool IsRateLimitError(ChunkProcessingResponse response)
    {
        if (string.IsNullOrEmpty(response.Error))
            return false;

        // Check for 429 status code or rate limit keywords in error message
        var error = response.Error.ToLowerInvariant();
        return error.Contains("429") || 
               error.Contains("rate limit") || 
               error.Contains("quota") ||
               error.Contains("resource exhausted") ||
               error.Contains("too many requests");
    }

    /// <summary>
    /// Cleans up the Gemini context cache after batch processing
    /// </summary>
    private async Task CleanupChunkContextCacheAsync()
    {
        if (batchState?.GeminiCacheName == null)
            return;

        try
        {
            currentFileName = "Cleaning up context cache...";
            StateHasChanged();

            var deleteResponse = await BatchAnalyzerService.DeleteContextCacheAsync(
                batchState.GeminiCacheName,
                settings.GeminiApiKey,
                settings.GoogleAppsScriptBatchUrl);

            if (!deleteResponse.Success)
            {
                Console.WriteLine($"Context cache cleanup warning: {deleteResponse.Error}");
            }
            else
            {
                Console.WriteLine($"Context cache deleted: {batchState.GeminiCacheName}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Exception cleaning up context cache: {ex.Message}");
        }
    }

    /// <summary>
    /// Creates the initial batch state for chunk-based processing
    /// </summary>
    private static BatchProcessingState CreateChunkBasedBatchState(int totalFiles, int totalChunks)
    {
        return new BatchProcessingState
        {
            IsActive = true,
            IsChunkBased = true,
            TotalFiles = totalFiles,
            TotalChunks = totalChunks,
            CurrentChunkIndex = 0,
            CompletedFiles = 0,
            FailedFiles = 0,
            SubmittedAt = DateTime.UtcNow,
            Status = new BatchJobStatus
            {
                BatchId = "chunk-based",
                State = BatchJobState.Processing,
                TotalFiles = totalFiles,
                CompletedFiles = 0
            }
        };
    }

    /// <summary>
    /// Prepares the list of files for batch processing.
    /// </summary>
    /// <returns>List of files to process, or null if preparation failed.</returns>
    private async Task<List<DriveFile>?> PrepareFilesForBatchAsync(bool isRetry)
    {
        List<DriveFile> files;

        if (isRetry)
        {
            files = GetRetryableFiles();
            ResetForRetry("Retrying failed files (batch mode)...");
        }
        else
        {
            files = [];
            ResetForFreshAnalysis("Fetching file list...");
        }

        StateHasChanged();

        if (!isRetry)
        {
            files = await FetchFilesFromDriveAsync();
            totalFiles = files.Count;
        }

        return files;
    }

    /// <summary>
    /// Fetches files from Google Drive based on settings.
    /// </summary>
    private async Task<List<DriveFile>> FetchFilesFromDriveAsync()
    {
        var specificNames = settings.SpecificFileNames?
            .Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.Trim())
            .Where(name => !string.IsNullOrEmpty(name))
            .ToList();

        if (specificNames?.Count > 0)
        {
            return await DriveService.GetFilesByNamesInFolderAsync(
                settings.DriveFolderId,
                specificNames,
                AuthService.CurrentToken!.AccessToken);
        }

        return await DriveService.ListPdfFilesInFolderAsync(
            settings.DriveFolderId,
            AuthService.CurrentToken!.AccessToken,
            settings.MaxFilesToProcess,
            settings.SkipFiles);
    }

    /// <summary>
    /// Validates file list and filters by size.
    /// </summary>
    /// <returns>Valid files, or null if validation failed.</returns>
    private List<DriveFile>? ValidateAndFilterBatchFiles(List<DriveFile> files, bool isRetry)
    {
        if (files.Count == 0)
        {
            HandleBatchError(isRetry ? "No failed files to retry" : "No PDF files found in the specified folder");
            return null;
        }

        var validFiles = FilterFilesBySize(files);

        if (validFiles.Count == 0)
        {
            HandleBatchError("All files exceed the size limit");
            return null;
        }

        return validFiles;
    }

    /// <summary>
    /// Gets the analysis prompt from the current schema.
    /// </summary>
    private string GetAnalysisPrompt()
    {
        return currentSchema != null
            ? PromptGenerator.GeneratePrompt(currentSchema)
            : throw new InvalidOperationException("No analysis schema loaded");
    }

    /// <summary>
    /// Handles batch processing errors by setting error state and resetting.
    /// </summary>
    private void HandleBatchError(string errorMessage)
    {
        authError = errorMessage;
        isProcessing = false;
        ResetBatchState();
        StateHasChanged();
    }

    /// <summary>
    /// Start batch processing mode (deprecated, use StartBatchAnalysis instead)
    /// </summary>
    [Obsolete("Use StartBatchAnalysis instead")]
    private async Task StartBatch(bool isRetry = false)
    {
        await StartBatchAnalysis(isRetry);
    }

    [JSInvokable]
    public async Task OnBatchStatusUpdate(JsonElement statusJson)
    {
        try
        {
            var status = JsonSerializer.Deserialize<BatchJobStatus>(statusJson, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (status == null || batchState == null) return;

            batchState.Status = status;
            batchState.LastPolledAt = DateTime.UtcNow;
            batchState.PollCount++;

            elapsedTime = DateTime.UtcNow - (runStartTime ?? DateTime.UtcNow);
            processedCount = status.CompletedFiles;
            currentFileName = $"Batch processing: {status.CompletedFiles}/{status.TotalFiles} files ({status.ProgressPercent}%)";

            // Check for storage quota error
            if (status.StorageQuotaError)
            {
                Console.WriteLine($"Storage quota error detected: {status.StorageErrorDetails}");
                authError = $"Storage quota error: {status.StorageErrorDetails ?? "Google Apps Script storage limit exceeded"}. Processed {status.CompletedFiles}/{status.TotalFiles} files before failure.";
                
                // Stop polling
                if (batchState.BatchId != null)
                {
                    await JS.InvokeVoidAsync("stopBatchPolling", batchState.BatchId);
                }
                
                StopBatchTimeoutTimer();
                isProcessing = false;
                
                await InvokeAsync(StateHasChanged);
                return;
            }

            await InvokeAsync(StateHasChanged);

            if (status.State == BatchJobState.Completed || 
                status.State == BatchJobState.PartiallyCompleted ||
                status.State == BatchJobState.Failed ||
                status.State == BatchJobState.Cancelled)
            {
                await HandleBatchCompletion(status);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error processing batch status update: {ex.Message}");
        }
    }

    private async Task HandleBatchCompletion(BatchJobStatus status)
    {
        try
        {
            StopBatchTimeoutTimer();

            if (batchState?.BatchId == null)
            {
                authError = "Batch state lost during processing";
                isProcessing = false;
                await InvokeAsync(StateHasChanged);
                return;
            }

            currentFileName = "Fetching batch results...";
            await InvokeAsync(StateHasChanged);

            var batchResults = await BatchAnalyzerService.GetBatchResultsAsync(
                batchState.BatchId,
                settings.GoogleAppsScriptBatchUrl);

            if (!batchResults.Success)
            {
                authError = $"Failed to fetch batch results: {batchResults.Error}";
                isProcessing = false;
                ResetBatchState();
                await InvokeAsync(StateHasChanged);
                return;
            }

            var (documentResults, documentErrors) = BatchAnalyzerService.ParseBatchResults(
                batchResults,
                currentBatchFileMap ?? new Dictionary<string, DriveFile>());

            results.AddRange(documentResults);
            errors.AddRange(documentErrors);
            processedCount = results.Count;

            foreach (var result in documentResults)
            {
                fileProgressList.Add(new FileProgress(result.FileName, null, true, false));
            }
            foreach (var error in documentErrors)
            {
                fileProgressList.Add(new FileProgress(error.FileName, null, false, false));
            }

            // Cleanup batch data from storage (including Gemini server-side cache)
            currentFileName = "Cleaning up batch storage...";
            await InvokeAsync(StateHasChanged);
            
            var cleanupResult = await BatchAnalyzerService.CleanupBatchAsync(
                batchState.BatchId,
                batchState.ContextCacheId,
                settings.GeminiApiKey,
                settings.GoogleAppsScriptBatchUrl);
            
            if (!cleanupResult.Success)
            {
                Console.WriteLine($"Batch cleanup warning: {cleanupResult.Error}");
            }

            ResetBatchState();
            FinalizeAnalysisRun();

            await JS.InvokeVoidAsync("stopBatchPolling", status.BatchId);
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception ex)
        {
            authError = $"Error handling batch completion: {ex.Message}";
            isProcessing = false;
            ResetBatchState();
            await InvokeAsync(StateHasChanged);
        }
    }

    private void StartBatchTimeoutTimer()
    {
        StopBatchTimeoutTimer();
        
        batchTimeoutHandler = new BatchTimeoutHandler();
        batchTimeoutHandler.OnTimeout += HandleBatchTimeout;
        batchTimeoutHandler.Start(settings.BatchTimeoutMinutes);
    }

    /// <summary>
    /// Creates the initial batch processing state for tracking progress.
    /// </summary>
    /// <param name="fileCount">Number of files in the batch.</param>
    /// <returns>A new BatchProcessingState instance.</returns>
    private static BatchProcessingState CreateInitialBatchState(int fileCount)
    {
        return new BatchProcessingState
        {
            IsActive = true,
            BatchId = null, // Will be set after submission
            ContextCacheId = null,
            UsesGeminiCache = false,
            SubmittedAt = DateTime.UtcNow,
            Status = new BatchJobStatus
            {
                BatchId = "pending",
                State = BatchJobState.Processing,
                TotalFiles = fileCount,
                CompletedFiles = 0
            }
        };
    }

    /// <summary>
    /// Resets batch-specific state after completion or cancellation.
    /// </summary>
    private void ResetBatchState()
    {
        batchState = null;
        currentBatchFileMap = null;
    }

    private async Task HandleBatchTimeout()
    {
        await InvokeAsync(async () =>
        {
            if (batchState?.IsActive == true)
            {
                authError = $"Batch processing timed out after {settings.BatchTimeoutMinutes} minutes";

                // Cancel chunk processing if active
                chunkCancellationTokenSource?.Cancel();

                if (batchState.BatchId != null)
                {
                    await JS.InvokeVoidAsync("stopBatchPolling", batchState.BatchId);
                }

                await CleanupChunkContextCacheAsync();
                ResetBatchState();
                isProcessing = false;
                StateHasChanged();
            }
        });
    }

    private void StopBatchTimeoutTimer()
    {
        if (batchTimeoutHandler != null)
        {
            batchTimeoutHandler.OnTimeout -= HandleBatchTimeout;
            batchTimeoutHandler.Dispose();
            batchTimeoutHandler = null;
        }
    }

    private async Task CancelBatchProcessing()
    {
        // Cancel chunk processing
        chunkCancellationTokenSource?.Cancel();

        if (batchState?.BatchId != null)
        {
            await JS.InvokeVoidAsync("stopBatchPolling", batchState.BatchId);
        }
        
        await CleanupChunkContextCacheAsync();
        StopBatchTimeoutTimer();
        ResetBatchState();
        FinalizeAnalysisRun();
        authError = "Batch processing cancelled";
        StateHasChanged();
    }

    private void DisposeBatch()
    {
        dotNetRef?.Dispose();
        chunkCancellationTokenSource?.Dispose();
        StopBatchTimeoutTimer();
        _ = JS.InvokeVoidAsync("stopAllBatchPolling");
    }
}