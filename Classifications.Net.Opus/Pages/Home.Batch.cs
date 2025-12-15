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
    private CancellationTokenSource? batchCancellationTokenSource;

    // Retry configuration for rate limiting
    private const int MaxChunkRetries = 5;
    private const int InitialRetryDelayMs = 2000;
    private const int MaxRetryDelayMs = 60000;
    private const int BaseChunkDelayMs = 1000;

    /// <summary>
    /// Start batch processing mode - always uses True Batch API when Batch Processing is enabled
    /// </summary>
    private async Task StartBatchAnalysis(bool isRetry = false)
    {
        if (settings.UseBatchProcessing && !string.IsNullOrEmpty(settings.GoogleAppsScriptTrueBatchUrl))
        {
            await StartTrueBatchAnalysis(isRetry);
        }
        else
        {
            await StartChunkBasedBatchAnalysis(isRetry);
        }
    }

    /// <summary>
    /// Start true batch analysis using Gemini Batch API with File API
    /// </summary>
    private async Task StartTrueBatchAnalysis(bool isRetry = false)
    {
        InitializeAnalysisRun();
        batchCancellationTokenSource = new CancellationTokenSource();

        var files = await PrepareFilesForBatchAsync(isRetry);
        if (files == null) return;

        var validFiles = ValidateAndFilterBatchFiles(files, isRetry);
        if (validFiles == null) return;

        try
        {
            var prompt = GetAnalysisPrompt();
            currentBatchFileMap = validFiles.ToDictionary(f => f.Id, f => f);
            
            var batchId = $"true_batch_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}";
            
            // Initialize batch state for true batch processing
            batchState = new BatchProcessingState
            {
                IsActive = true,
                IsTrueBatch = true,
                IsChunkBased = false,
                BatchId = batchId,
                TotalFiles = validFiles.Count,
                SubmittedAt = DateTime.UtcNow,
                CurrentPhase = TrueBatchPhase.Initializing,
                Status = new BatchJobStatus
                {
                    BatchId = batchId,
                    State = BatchJobState.Pending,
                    TotalFiles = validFiles.Count,
                    CompletedFiles = 0,
                    FailedFiles = 0
                }
            };
            
            currentFileName = "Initializing batch processing...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            await Task.Delay(50);
            
            // Phase 1: Create context cache (optional)
            if (settings.UseContextCaching)
            {
                batchState.CurrentPhase = TrueBatchPhase.CreatingCache;
                currentFileName = "Creating context cache...";
                batchState.CurrentStatusMessage = currentFileName;
                StateHasChanged();
                
                var cacheResponse = await BatchAnalyzerService.CreateTrueBatchContextCacheAsync(
                    prompt,
                    settings.GeminiApiKey,
                    settings.GeminiModel,
                    settings.GoogleAppsScriptTrueBatchUrl,
                    settings.ContextCacheTtlSeconds);
                
                if (cacheResponse.Success && cacheResponse.GeminiCacheName != null)
                {
                    batchState.GeminiCacheName = cacheResponse.GeminiCacheName;
                    batchState.UsesGeminiCache = true;
                    Console.WriteLine($"Created Gemini context cache: {cacheResponse.GeminiCacheName}");
                }
                else
                {
                    var cacheError = cacheResponse.Error ?? "Unknown error";
                    Console.WriteLine($"Context cache creation failed: {cacheError}, proceeding without cache");
                    
                    if (IsCorsError(cacheError))
                    {
                        authError = cacheError;
                        batchState.ErrorMessage = cacheError;
                        StateHasChanged();
                        FinalizeAnalysisRun();
                        return;
                    }
                    
                    batchState.CacheFallbackReason = $"Context cache creation failed: {cacheError}";
                }
            }
            
            StartBatchTimeoutTimer();
            
            // Phase 2: Upload files to Gemini File API
            batchState.CurrentPhase = TrueBatchPhase.UploadingFiles;
            currentFileName = "Uploading files to Gemini File API...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            
            var uploadChunkSize = settings.TrueBatchUploadChunkSize > 0 ? settings.TrueBatchUploadChunkSize : 50;
            var uploadChunks = validFiles
                .Select((file, index) => new { file, index })
                .GroupBy(x => x.index / uploadChunkSize)
                .Select(g => g.Select(x => x.file).ToList())
                .ToList();
            
            var allFileMappings = new Dictionary<string, TrueBatchFileMapping>();
            string? currentBatchId = batchId;
            
            for (int i = 0; i < uploadChunks.Count; i++)
            {
                if (batchCancellationTokenSource?.Token.IsCancellationRequested == true)
                {
                    Console.WriteLine("File upload cancelled");
                    break;
                }
                
                var chunk = uploadChunks[i];
                var startFile = i * uploadChunkSize + 1;
                var endFile = Math.Min((i + 1) * uploadChunkSize, validFiles.Count);
                
                currentFileName = $"Uploading files {startFile}-{endFile}/{validFiles.Count}...";
                batchState.CurrentStatusMessage = currentFileName;
                batchState.UploadedFilesCount = (i * uploadChunkSize);
                StateHasChanged();
                
                var uploadResponse = await BatchAnalyzerService.UploadFilesToGeminiAsync(
                    chunk,
                    AuthService.CurrentToken!.AccessToken,
                    settings.GeminiApiKey,
                    settings.GoogleAppsScriptTrueBatchUrl,
                    currentBatchId,
                    i);
                
                // Add logging here
                Console.WriteLine($"Chunk {i + 1}/{uploadChunks.Count}: Success={uploadResponse.Success}, Uploaded={uploadResponse.UploadedFiles}, Failed={uploadResponse.FailedFiles}, Total={uploadResponse.TotalFiles}, FileMappings={(uploadResponse.FileMappings?.Count ?? 0)}");
                if (!string.IsNullOrEmpty(uploadResponse.Error))
                {
                    Console.WriteLine($"Chunk {i + 1} error: {uploadResponse.Error}");
                }
                if (uploadResponse.Errors != null && uploadResponse.Errors.Count > 0)
                {
                    Console.WriteLine($"Chunk {i + 1} file errors: {uploadResponse.Errors.Count} errors");
                    foreach (var err in uploadResponse.Errors.Take(5)) // Log first 5 errors
                    {
                        Console.WriteLine($"  - {err.FileName}: {err.Error}");
                    }
                }

                if (!uploadResponse.Success)
                {
                    var errorMsg = uploadResponse.Error ?? "Unknown error";
                    if (IsCorsError(errorMsg))
                    {
                        authError = errorMsg;
                    }
                    else
                    {
                        authError = $"Failed to upload files: {errorMsg}";
                    }
                    
                    batchState.ErrorMessage = authError;
                    currentFileName = $"Error: {authError}";
                    batchState.CurrentStatusMessage = currentFileName;
                    StateHasChanged();
                    FinalizeAnalysisRun();
                    return;
                }
                
                if (uploadResponse.FileMappings != null && uploadResponse.FileMappings.Count > 0)
                {
                    foreach (var mapping in uploadResponse.FileMappings.Values)
                    {
                        allFileMappings[mapping.FileId] = mapping;
                    }
                }
                else if (uploadResponse.UploadedFiles == 0 && uploadResponse.Success)
                {
                    // Log warning if chunk succeeded but no files were uploaded
                    Console.WriteLine($"Warning: Chunk {i + 1} returned success but uploaded 0 files. Failed: {uploadResponse.FailedFiles}");
                    if (uploadResponse.Errors != null && uploadResponse.Errors.Count > 0)
                    {
                        Console.WriteLine($"First few errors from chunk {i + 1}:");
                        foreach (var err in uploadResponse.Errors.Take(3))
                        {
                            Console.WriteLine($"  - {err.FileName}: {err.Error}");
                        }
                    }
                }
                
                batchState.UploadedFilesCount = allFileMappings.Count;
                currentBatchId = uploadResponse.BatchId ?? currentBatchId;
                
                if (i < uploadChunks.Count - 1)
                {
                    await Task.Delay(1000, batchCancellationTokenSource?.Token ?? CancellationToken.None);
                }
            }
            
            if (allFileMappings.Count == 0)
            {
                authError = "No files were successfully uploaded to Gemini File API";
                FinalizeAnalysisRun();
                return;
            }
            
            // Phase 3: Create JSONL file
            batchState.CurrentPhase = TrueBatchPhase.CreatingJsonl;
            currentFileName = "Creating batch JSONL file...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            
            // Debug: Log the file mappings being sent for JSONL creation
            Console.WriteLine($"[JSONL DEBUG] Creating JSONL with {allFileMappings.Count} file mappings");
            foreach (var mapping in allFileMappings.Take(2)) // Log first 2 for debugging
            {
                Console.WriteLine($"[JSONL DEBUG] File: {mapping.Key} -> GeminiFileUri: {mapping.Value.GeminiFileUri}");
            }
            
            var jsonlResponse = await BatchAnalyzerService.CreateBatchJsonlAsync(
                allFileMappings,
                batchState.GeminiCacheName == null ? prompt : null,
                batchState.GeminiCacheName,
                settings.GeminiModel,
                settings.GoogleAppsScriptTrueBatchUrl,
                currentBatchId!);
            
            if (!jsonlResponse.Success || string.IsNullOrEmpty(jsonlResponse.JsonlContent))
            {
                authError = $"Failed to create JSONL: {jsonlResponse.Error}";
                FinalizeAnalysisRun();
                return;
            }
            
            // Store line mapping for C#-based result parsing (no GAS dependency)
            batchState.LineMapping = jsonlResponse.LineMapping;
            Console.WriteLine($"[JSONL] Stored {jsonlResponse.LineMapping?.Count ?? 0} line mappings for result correlation");
            
            // Debug: Log the JSONL content to verify format
            Console.WriteLine($"[JSONL DEBUG] Line count: {jsonlResponse.JsonlLineCount}");
            var firstLine = jsonlResponse.JsonlContent?.Split('\n').FirstOrDefault();
            Console.WriteLine($"[JSONL DEBUG] First line: {firstLine}");
            
            // Phase 4: Submit batch job
            batchState.CurrentPhase = TrueBatchPhase.SubmittingBatch;
            currentFileName = "Submitting batch job to Gemini...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            
            var submitResponse = await BatchAnalyzerService.SubmitTrueBatchJobAsync(
                jsonlResponse.JsonlContent,
                settings.GeminiApiKey,
                settings.GeminiModel,
                settings.GoogleAppsScriptTrueBatchUrl,
                currentBatchId!);
            
            if (!submitResponse.Success || string.IsNullOrEmpty(submitResponse.GeminiBatchName))
            {
                // Don't add prefix - the error message already contains the full error
                authError = submitResponse.Error ?? "Failed to submit batch job";
                FinalizeAnalysisRun();
                return;
            }
            
            batchState.GeminiBatchName = submitResponse.GeminiBatchName;
            batchState.BatchId = currentBatchId;
            batchState.Status!.BatchId = currentBatchId;
            batchState.Status.State = BatchJobState.Pending;
            
            // Phase 5: Poll for completion
            batchState.CurrentPhase = TrueBatchPhase.WaitingForCompletion;
            currentFileName = "Batch job submitted, waiting for completion...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            
            await PollTrueBatchStatusAsync(submitResponse.GeminiBatchName, currentBatchId!);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("True batch processing cancelled");
            authError = "Batch processing was cancelled";
        }
        catch (Exception ex)
        {
            authError = $"True batch processing failed: {ex.Message}";
            Console.WriteLine($"Exception in true batch processing: {ex}");
        }
        finally
        {
            // Always cleanup uploaded files and context cache on exit
            // Use batchState.Status.BatchId which is set during initialization
            await CleanupTrueBatchResourcesAsync(batchState?.Status?.BatchId);
            FinalizeAnalysisRun();
            StateHasChanged();
        }
    }

    /// <summary>
    /// Cleans up true batch resources (uploaded files, JSONL, context cache)
    /// </summary>
    private async Task CleanupTrueBatchResourcesAsync(string? batchId)
    {
        try
        {
            // Only cleanup if we have a batch ID (files were uploaded)
            if (!string.IsNullOrEmpty(batchId))
            {
                Console.WriteLine($"Cleaning up true batch resources for batch: {batchId}");
                await BatchAnalyzerService.CleanupGeminiBatchFilesAsync(
                    batchId,
                    settings.GeminiApiKey,
                    settings.GoogleAppsScriptTrueBatchUrl);
            }
            
            // Also cleanup context cache if it was created
            if (!string.IsNullOrEmpty(batchState?.GeminiCacheName))
            {
                Console.WriteLine($"Cleaning up context cache: {batchState.GeminiCacheName}");
                await BatchAnalyzerService.DeleteContextCacheAsync(
                    batchState.GeminiCacheName,
                    settings.GeminiApiKey,
                    settings.GoogleAppsScriptTrueBatchUrl);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: Failed to cleanup true batch resources: {ex.Message}");
            // Don't throw - cleanup errors shouldn't prevent the UI from updating
        }
    }

    /// <summary>
    /// Polls Gemini Batch API for batch job completion
    /// </summary>
    private async Task PollTrueBatchStatusAsync(string geminiBatchName, string batchId)
    {
        var pollIntervalMs = settings.BatchPollingIntervalMs > 0 ? settings.BatchPollingIntervalMs : 30000;
        var maxPollTimeMs = settings.BatchTimeoutMinutes * 60 * 1000;
        var startTime = DateTime.UtcNow;
        int pollCount = 0;
        
        while (batchState?.IsActive == true)
        {
            if (batchCancellationTokenSource?.Token.IsCancellationRequested == true)
            {
                break;
            }
            
            var elapsedMs = (DateTime.UtcNow - startTime).TotalMilliseconds;
            if (elapsedMs > maxPollTimeMs)
            {
                authError = $"Batch job polling timed out after {settings.BatchTimeoutMinutes} minutes";
                break;
            }
            
            try
            {
                pollCount++;
                var status = await BatchAnalyzerService.PollGeminiBatchStatusAsync(geminiBatchName, settings.GeminiApiKey);
                
                if (!status.Success)
                {
                    authError = $"Failed to poll batch status: {status.Error}";
                    break;
                }
                
                var batchJobState = status.ToBatchJobState();
                batchState!.Status!.State = batchJobState;
                batchState.PollCount = pollCount;
                batchState.LastPolledAt = DateTime.UtcNow;
                
                // Show progress if stats are available
                var statsInfo = status.Metadata?.BatchStats != null 
                    ? $" ({status.Metadata.BatchStats.CompletedRequests}/{status.Metadata.BatchStats.TotalRequests})"
                    : "";
                currentFileName = $"Batch status: {status.State ?? "unknown"}{statsInfo} (poll #{pollCount})";
                batchState.CurrentStatusMessage = currentFileName;
                elapsedTime = DateTime.UtcNow - (runStartTime ?? DateTime.UtcNow);
                StateHasChanged();
                
                // Check Done flag first (most reliable), then state string
                if (status.Done || 
                    status.State == "SUCCEEDED" || status.State == "FAILED" ||
                    status.State == "BATCH_STATE_SUCCEEDED" || status.State == "BATCH_STATE_FAILED")
                {
                    Console.WriteLine($"[BatchPoll] Batch completed. Done={status.Done}, State={status.State}");
                    batchState.CurrentPhase = TrueBatchPhase.RetrievingResults;
                    
                    // Get responsesFile from the poll response
                    var responsesFile = status.Response?.ResponsesFile 
                                     ?? status.Metadata?.Output?.ResponsesFile;
                    Console.WriteLine($"[BatchPoll] ResponsesFile: {responsesFile}");
                    
                    await GetTrueBatchResultsAsync(geminiBatchName, batchId, responsesFile);
                    break;
                }
                
                await Task.Delay(pollIntervalMs, batchCancellationTokenSource?.Token ?? CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error polling batch status: {ex.Message}");
                await Task.Delay(pollIntervalMs, batchCancellationTokenSource?.Token ?? CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Retrieves and parses results from completed batch job
    /// </summary>
    private async Task GetTrueBatchResultsAsync(string geminiBatchName, string batchId, string? responsesFile)
    {
        try
        {
            currentFileName = "Retrieving batch results...";
            batchState!.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            
            GeminiBatchResultsResponse resultsResponse;
            
            // Use direct C# method if we have responsesFile and lineMapping (no GAS dependency)
            if (!string.IsNullOrEmpty(responsesFile) && batchState.LineMapping != null && batchState.LineMapping.Count > 0)
            {
                Console.WriteLine($"[BatchResults] Using direct C# method with {batchState.LineMapping.Count} mappings");
                resultsResponse = await BatchAnalyzerService.GetBatchResultsDirectAsync(
                    responsesFile,
                    settings.GeminiApiKey,
                    batchId,
                    batchState.LineMapping);
            }
            else
            {
                // Fallback to GAS script if direct method can't be used
                Console.WriteLine($"[BatchResults] Falling back to GAS script (responsesFile: {responsesFile}, mappings: {batchState.LineMapping?.Count ?? 0})");
                resultsResponse = await BatchAnalyzerService.GetGeminiBatchResultsViaScriptAsync(
                    geminiBatchName,
                    settings.GeminiApiKey,
                    batchId,
                    settings.GoogleAppsScriptTrueBatchUrl);
            }
            
            if (!resultsResponse.Success)
            {
                authError = $"Failed to get batch results: {resultsResponse.Error}";
                return;
            }
            
            // Parse and add results
            if (resultsResponse.Results.Count > 0 || resultsResponse.Errors.Count > 0)
            {
                var (documentResults, documentErrors) = BatchAnalyzerService.ParseBatchResults(
                    new BatchJobResults 
                    { 
                        Success = true, 
                        BatchId = batchId, 
                        Results = resultsResponse.Results, 
                        Errors = resultsResponse.Errors 
                    },
                    currentBatchFileMap ?? new Dictionary<string, DriveFile>());
                
                results.AddRange(documentResults);
                errors.AddRange(documentErrors);
                processedCount = results.Count;
                
                batchState.CompletedFiles = documentResults.Count;
                batchState.FailedFiles = documentErrors.Count;
                
                foreach (var result in documentResults)
                {
                    fileProgressList.Add(new FileProgress(result.FileName, null, true, false));
                }
                foreach (var error in documentErrors)
                {
                    fileProgressList.Add(new FileProgress(error.FileName, null, false, false));
                }
            }
            else
            {
                Console.WriteLine($"[BatchResults] Warning: No results or errors returned. Response message: {resultsResponse.Message}");
            }
            
            // Phase 6: Cleanup
            batchState.CurrentPhase = TrueBatchPhase.CleaningUp;
            currentFileName = "Cleaning up uploaded files...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
            
            await BatchAnalyzerService.CleanupGeminiBatchFilesAsync(
                batchId,
                settings.GeminiApiKey,
                settings.GoogleAppsScriptTrueBatchUrl);
            
            batchState.CurrentPhase = TrueBatchPhase.Completed;
            currentFileName = "Batch processing complete";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error getting batch results: {ex.Message}");
            authError = $"Error retrieving results: {ex.Message}";
        }
    }

    /// <summary>
    /// Start chunk-based batch analysis (original implementation)
    /// </summary>
    private async Task StartChunkBasedBatchAnalysis(bool isRetry = false)
    {
        InitializeAnalysisRun();
        batchCancellationTokenSource = new CancellationTokenSource();

        var files = await PrepareFilesForBatchAsync(isRetry);
        if (files == null) return;

        var validFiles = ValidateAndFilterBatchFiles(files, isRetry);
        if (validFiles == null) return;

        try
        {
            var prompt = GetAnalysisPrompt();
            currentBatchFileMap = validFiles.ToDictionary(f => f.Id, f => f);
            
            const int chunkSize = 10;
            var chunks = validFiles
                .Select((file, index) => new { file, index })
                .GroupBy(x => x.index / chunkSize)
                .Select(g => g.Select(x => x.file).ToList())
                .ToList();

            batchState = CreateChunkBasedBatchState(validFiles.Count, chunks.Count);
            
            currentFileName = "Creating context cache...";
            StateHasChanged();

            var cacheResponse = await CreateChunkContextCacheAsync(prompt);
            if (cacheResponse != null)
            {
                batchState.GeminiCacheName = cacheResponse.GeminiCacheName;
                batchState.UsesGeminiCache = cacheResponse.UsesGeminiCache;
            }

            StartBatchTimeoutTimer();

            int currentChunkDelayMs = BaseChunkDelayMs;

            for (int i = 0; i < chunks.Count; i++)
            {
                if (batchCancellationTokenSource?.Token.IsCancellationRequested == true)
                {
                    Console.WriteLine("Chunk processing cancelled");
                    break;
                }

                var chunk = chunks[i];
                batchState.CurrentChunkIndex = i;
                batchState.CurrentChunkStartedAt = DateTime.UtcNow;
                
                currentFileName = $"Processing chunk {i + 1}/{chunks.Count} ({chunk.Count} files)...";
                batchState.CurrentStatusMessage = currentFileName;
                StateHasChanged();

                var (chunkResponse, wasRateLimited) = await ProcessSingleChunkWithRateLimitInfoAsync(
                    chunk, 
                    prompt, 
                    batchState.GeminiCacheName, 
                    i, 
                    chunks.Count);

                if (chunkResponse == null)
                {
                    batchState.ErrorMessage = $"Failed to process chunk {i + 1}";
                    break;
                }

                if (wasRateLimited)
                {
                    currentChunkDelayMs = Math.Min(currentChunkDelayMs * 2, MaxRetryDelayMs / 2);
                    Console.WriteLine($"Rate limiting detected, increasing inter-chunk delay to {currentChunkDelayMs}ms");
                }

                var (chunkResults, chunkErrors) = BatchAnalyzerService.ParseChunkResults(
                    chunkResponse, 
                    currentBatchFileMap);

                results.AddRange(chunkResults);
                errors.AddRange(chunkErrors);

                batchState.CompletedFiles += chunkResponse.CompletedFiles;
                batchState.FailedFiles += chunkResponse.FailedFiles;
                batchState.LastChunkProcessingTimeMs = chunkResponse.ProcessingTimeMs;
                
                processedCount = batchState.CompletedFiles;
                elapsedTime = DateTime.UtcNow - (runStartTime ?? DateTime.UtcNow);

                foreach (var result in chunkResults)
                {
                    fileProgressList.Add(new FileProgress(result.FileName, null, true, false));
                }
                foreach (var error in chunkErrors)
                {
                    fileProgressList.Add(new FileProgress(error.FileName, null, false, false));
                }

                StateHasChanged();

                if (i < chunks.Count - 1)
                {
                    await Task.Delay(currentChunkDelayMs, batchCancellationTokenSource?.Token ?? CancellationToken.None);
                }
            }

            await CleanupChunkContextCacheAsync();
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
            batchCancellationTokenSource?.Dispose();
            batchCancellationTokenSource = null;
        }
    }

    /// <summary>
    /// Creates a context cache for chunk-based processing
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
    /// Processes a single chunk with rate limit handling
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
            if (batchCancellationTokenSource?.Token.IsCancellationRequested == true)
            {
                return (CreateCancelledChunkResponse(chunkFiles, chunkIndex, totalChunks), wasRateLimited);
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
                    geminiCacheName == null ? prompt : null,
                    chunkIndex,
                    totalChunks);

                if (!response.Success && IsRateLimitError(response))
                {
                    wasRateLimited = true;
                    attempt++;
                    if (attempt < MaxChunkRetries)
                    {
                        Console.WriteLine($"Rate limit hit for chunk {chunkIndex + 1}, attempt {attempt}/{MaxChunkRetries}. Waiting {delayMs}ms...");
                        currentFileName = $"Rate limited - waiting {delayMs / 1000}s (attempt {attempt}/{MaxChunkRetries})...";
                        StateHasChanged();

                        await Task.Delay(delayMs, batchCancellationTokenSource?.Token ?? CancellationToken.None);
                        
                        delayMs = Math.Min(delayMs * 2, MaxRetryDelayMs);
                        delayMs += Random.Shared.Next(0, 1000);
                        continue;
                    }
                }

                if (!response.Success && !string.IsNullOrEmpty(response.Error))
                {
                    Console.WriteLine($"Chunk {chunkIndex + 1} processing error: {response.Error}");
                    
                    if (response.Results.Count == 0 && response.Errors.Count == 0)
                    {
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
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception processing chunk {chunkIndex + 1}: {ex.Message}");
                return (CreateErrorChunkResponse(chunkFiles, chunkIndex, totalChunks, ex.Message), wasRateLimited);
            }
        }

        return (CreateErrorChunkResponse(chunkFiles, chunkIndex, totalChunks, "Max retries exceeded due to rate limiting"), wasRateLimited);
    }

    private static ChunkProcessingResponse CreateCancelledChunkResponse(List<DriveFile> files, int chunkIndex, int totalChunks) =>
        CreateErrorChunkResponse(files, chunkIndex, totalChunks, "Processing cancelled");

    private static ChunkProcessingResponse CreateErrorChunkResponse(List<DriveFile> files, int chunkIndex, int totalChunks, string error) =>
        new()
        {
            Success = false,
            ChunkIndex = chunkIndex,
            TotalChunks = totalChunks,
            FilesInChunk = files.Count,
            FailedFiles = files.Count,
            Errors = files.Select(f => new BatchFileError
            {
                FileId = f.Id,
                FileName = f.Name,
                Error = error
            }).ToList(),
            Error = error
        };

    private static bool IsRateLimitError(ChunkProcessingResponse response)
    {
        if (string.IsNullOrEmpty(response.Error))
            return false;

        var error = response.Error.ToLowerInvariant();
        return error.Contains("429") || 
               error.Contains("rate limit") || 
               error.Contains("quota") ||
               error.Contains("resource exhausted") ||
               error.Contains("too many requests");
    }

    private static bool IsCorsError(string error)
    {
        return error.Contains("CORS", StringComparison.OrdinalIgnoreCase) || 
               error.Contains("Access-Control-Allow-Origin", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Cleans up the Gemini context cache
    /// </summary>
    private async Task CleanupChunkContextCacheAsync()
    {
        if (batchState?.GeminiCacheName == null)
            return;

        try
        {
            currentFileName = "Cleaning up context cache...";
            StateHasChanged();

            var scriptUrl = settings.UseBatchProcessing 
                ? settings.GoogleAppsScriptTrueBatchUrl 
                : settings.GoogleAppsScriptBatchUrl;

            var deleteResponse = await BatchAnalyzerService.DeleteContextCacheAsync(
                batchState.GeminiCacheName,
                settings.GeminiApiKey,
                scriptUrl);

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

    private static BatchProcessingState CreateChunkBasedBatchState(int totalFiles, int totalChunks) =>
        new()
        {
            IsActive = true,
            IsChunkBased = true,
            IsTrueBatch = false,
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

    /// <summary>
    /// Prepares files for batch processing
    /// </summary>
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

    private string GetAnalysisPrompt()
    {
        return currentSchema != null
            ? PromptGenerator.GeneratePrompt(currentSchema)
            : throw new InvalidOperationException("No analysis schema loaded");
    }

    private void HandleBatchError(string errorMessage)
    {
        authError = errorMessage;
        isProcessing = false;
        ResetBatchState();
        StateHasChanged();
    }

    private void ResetBatchState()
    {
        batchState = null;
        currentBatchFileMap = null;
    }

    private void StartBatchTimeoutTimer()
    {
        StopBatchTimeoutTimer();
        
        batchTimeoutHandler = new BatchTimeoutHandler();
        batchTimeoutHandler.OnTimeout += HandleBatchTimeout;
        batchTimeoutHandler.Start(settings.BatchTimeoutMinutes);
    }

    private async Task HandleBatchTimeout()
    {
        await InvokeAsync(async () =>
        {
            if (batchState?.IsActive == true)
            {
                authError = $"Batch processing timed out after {settings.BatchTimeoutMinutes} minutes";
                batchCancellationTokenSource?.Cancel();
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
        batchCancellationTokenSource?.Cancel();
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
        batchCancellationTokenSource?.Dispose();
        StopBatchTimeoutTimer();
    }
}

