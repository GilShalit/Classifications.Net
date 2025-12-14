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

    /// <summary>
    /// Start batch processing mode
    /// </summary>
    private async Task StartBatchAnalysis(bool isRetry = false)
    {
        InitializeAnalysisRun();

        var files = await PrepareFilesForBatchAsync(isRetry);
        if (files == null) return;

        var validFiles = ValidateAndFilterBatchFiles(files, isRetry);
        if (validFiles == null) return;

        try
        {
            var prompt = GetAnalysisPrompt();
            batchState = CreateInitialBatchState(validFiles.Count);
            currentBatchFileMap = validFiles.ToDictionary(f => f.Id, f => f);

            currentFileName = "Submitting batch...";
            StateHasChanged();

            var contextCacheId = await TryCreateContextCacheAsync(prompt);

            var batchResponse = await SubmitBatchJobAsync(validFiles, prompt, contextCacheId);
            if (batchResponse == null) return;

            await StartBatchPollingAsync(batchResponse.BatchId!);
        }
        catch (Exception ex)
        {
            HandleBatchError($"Batch analysis failed: {ex.Message}");
        }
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
    /// Attempts to create a context cache if enabled in settings.
    /// </summary>
    /// <returns>Context cache ID if created, null otherwise.</returns>
    private async Task<string?> TryCreateContextCacheAsync(string prompt)
    {
        if (!settings.UseContextCaching)
            return null;

        currentFileName = "Creating context cache...";
        StateHasChanged();

        var cacheResponse = await BatchAnalyzerService.CreateContextCacheAsync(
            prompt,
            settings.GeminiApiKey,
            settings.GeminiModel,
            settings.GoogleAppsScriptBatchUrl,
            settings.ContextCacheTtlSeconds);

        if (!cacheResponse.Success)
        {
            Console.WriteLine($"Cache creation failed: {cacheResponse.Error}");
            return null;
        }

        UpdateBatchStateWithCacheInfo(cacheResponse);
        LogCacheStatus(cacheResponse);

        return cacheResponse.CacheId;
    }

    /// <summary>
    /// Updates batch state with context cache information.
    /// </summary>
    private void UpdateBatchStateWithCacheInfo(ContextCacheResponse cacheResponse)
    {
        if (batchState == null) return;

        batchState.ContextCacheId = cacheResponse.CacheId;
        batchState.UsesGeminiCache = cacheResponse.UsesGeminiCache;
        batchState.CacheFallbackReason = cacheResponse.FallbackReason;
    }

    /// <summary>
    /// Logs context cache status to console.
    /// </summary>
    private static void LogCacheStatus(ContextCacheResponse cacheResponse)
    {
        if (!cacheResponse.UsesGeminiCache && !string.IsNullOrEmpty(cacheResponse.FallbackReason))
        {
            Console.WriteLine($"Gemini context caching not available, using local cache. Reason: {cacheResponse.FallbackReason}");
        }
        else if (cacheResponse.UsesGeminiCache)
        {
            Console.WriteLine($"Using Gemini server-side cache: {cacheResponse.GeminiCacheName}");
        }
    }

    /// <summary>
    /// Submits the batch job for processing.
    /// </summary>
    /// <returns>Batch response if successful, null otherwise.</returns>
    private async Task<BatchJobSubmissionResponse?> SubmitBatchJobAsync(
        List<DriveFile> validFiles,
        string prompt,
        string? contextCacheId)
    {
        currentFileName = $"Submitting {validFiles.Count} files for batch processing...";
        StateHasChanged();

        var batchResponse = await BatchAnalyzerService.SubmitBatchAsync(
            validFiles,
            AuthService.CurrentToken!.AccessToken,
            settings.GeminiApiKey,
            settings.GeminiModel,
            settings.GoogleAppsScriptBatchUrl,
            prompt,
            contextCacheId);

        if (!batchResponse.Success)
        {
            HandleBatchError($"Batch submission failed: {batchResponse.Error}");
            return null;
        }

        // Update batch state with actual batch ID
        if (batchState != null)
        {
            batchState.BatchId = batchResponse.BatchId;
            batchState.Status!.BatchId = batchResponse.BatchId!;
        }

        return batchResponse;
    }

    /// <summary>
    /// Starts polling for batch job status.
    /// </summary>
    private async Task StartBatchPollingAsync(string batchId)
    {
        currentFileName = "Batch submitted. Polling for results...";
        StateHasChanged();

        dotNetRef ??= DotNetObjectReference.Create(this);
        await JS.InvokeVoidAsync("startBatchPolling",
            batchId,
            settings.GoogleAppsScriptBatchUrl,
            settings.BatchPollingIntervalMs,
            dotNetRef);

        StartBatchTimeoutTimer();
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

                if (batchState.BatchId != null)
                {
                    await JS.InvokeVoidAsync("stopBatchPolling", batchState.BatchId);
                }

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
        if (batchState?.BatchId != null)
        {
            await JS.InvokeVoidAsync("stopBatchPolling", batchState.BatchId);
        }
        
        StopBatchTimeoutTimer();
        ResetBatchState();
        FinalizeAnalysisRun();
        authError = "Batch processing cancelled";
        StateHasChanged();
    }

    private void DisposeBatch()
    {
        dotNetRef?.Dispose();
        StopBatchTimeoutTimer();
        _ = JS.InvokeVoidAsync("stopAllBatchPolling");
    }
}