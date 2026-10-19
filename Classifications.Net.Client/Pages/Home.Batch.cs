using Classifications.Net.Client.Helpers;
using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using SharedModels = Classifications.Net.Shared.Models;

namespace Classifications.Net.Client.Pages;

/// <summary>
/// Partial class containing batch processing functionality for Home page
/// </summary>
public partial class Home
{
    // Batch processing state
    private BatchProcessingState? batchState;
    private Dictionary<string, DriveFile>? currentBatchFileMap;
    private BatchTimeoutHandler? batchTimeoutHandler;
    private CancellationTokenSource? batchCancellationTokenSource;
    private List<DriveFile>? missingBatchFiles;
    private List<DriveFile>? pendingRetryFiles;

    /// <summary>
    /// Start batch processing mode using Azure Functions API
    /// </summary>
    private async Task StartBatchAnalysis(bool isRetry = false)
    {
        await StartTrueBatchAnalysis(isRetry);
    }

    /// <summary>
    /// Start true batch analysis using Gemini Batch API via Azure Functions
    /// </summary>
    private async Task StartTrueBatchAnalysis(bool isRetry = false)
    {
        InitializeAnalysisRun();
        batchCancellationTokenSource = new CancellationTokenSource();

        var files = await PrepareFilesForBatchAsync(isRetry);
        if (files == null) return;

        var validFiles = ValidateAndFilterBatchFiles(files, isRetry);
        if (validFiles == null) return;

        // Gemini resources created by this run, deleted in finally so uploaded files
        // don't accumulate against the File API storage limit (they otherwise live 48 hours)
        var geminiFilesToDelete = new List<string>();
        string? jsonlFileName = null;
        string? geminiCacheName = null;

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
                GeminiModel = settings.GeminiModel,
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

                var cacheResponse = await AzureBatchService.CreateContextCacheAsync(
                    prompt,
                    settings.GeminiApiKey,
                    batchState.GeminiModel,
                    settings.AzureFunctionBaseUrl,
                    settings.ContextCacheTtlSeconds);

                if (cacheResponse.Success && cacheResponse.GeminiCacheName != null)
                {
                    batchState.GeminiCacheName = cacheResponse.GeminiCacheName;
                    batchState.UsesGeminiCache = true;
                    geminiCacheName = cacheResponse.GeminiCacheName;
                    Console.WriteLine($"Created Gemini context cache: {cacheResponse.GeminiCacheName}");
                }
                else
                {
                    var cacheError = cacheResponse.Error ?? "Unknown error";
                    Console.WriteLine($"Context cache creation failed: {cacheError}, proceeding without cache");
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

            var allFileMappings = new Dictionary<string, SharedModels.TrueBatchFileMapping>();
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

                var sharedFiles = chunk.Select(f => new SharedModels.DriveFile
                {
                    Id = f.Id,
                    Name = f.Name,
                    MimeType = f.MimeType,
                    Size = f.Size
                }).ToList();

                if (!await AuthService.EnsureValidTokenAsync(TokenRefreshMargin))
                {
                    authError = SessionExpiredMessage;
                    batchState.ErrorMessage = authError;
                    currentFileName = $"Error: {authError}";
                    batchState.CurrentStatusMessage = currentFileName;
                    StateHasChanged();
                    FinalizeAnalysisRun();
                    return;
                }

                var uploadResponse = await AzureBatchService.UploadFilesToGeminiAsync(
                    sharedFiles,
                    AuthService.CurrentToken!.AccessToken,
                    settings.GeminiApiKey,
                    settings.AzureFunctionBaseUrl,
                    currentBatchId,
                    i);

                Console.WriteLine($"Chunk {i + 1}/{uploadChunks.Count}: Success={uploadResponse.Success}, Uploaded={uploadResponse.UploadedFiles}, Failed={uploadResponse.FailedFiles}");
                if (!string.IsNullOrEmpty(uploadResponse.Error))
                {
                    Console.WriteLine($"Chunk {i + 1} error: {uploadResponse.Error}");
                }

                if (!uploadResponse.Success)
                {
                    var chunkFileNames = string.Join(", ", chunk.Select(f => f.Name));
                    authError = $"Failed to upload files (chunk {i + 1}/{uploadChunks.Count}): {uploadResponse.Error ?? "Unknown error"}. Files in chunk: {chunkFileNames}";
                    Console.WriteLine(authError);
                    batchState.ErrorMessage = authError;
                    currentFileName = $"Error: {authError}";
                    batchState.CurrentStatusMessage = currentFileName;
                    StateHasChanged();
                    FinalizeAnalysisRun();
                    return;
                }

                foreach (var fileError in uploadResponse.Errors)
                {
                    Console.WriteLine($"Chunk {i + 1} file error: {fileError.FileName}: {fileError.Error}");
                }

                var chunkMappingCount = uploadResponse.FileMappings?.Count ?? 0;
                if (uploadResponse.FileMappings != null && chunkMappingCount > 0)
                {
                    foreach (var mapping in uploadResponse.FileMappings.Values)
                    {
                        allFileMappings[mapping.FileId] = mapping;
                        if (!string.IsNullOrEmpty(mapping.GeminiFileName))
                        {
                            geminiFilesToDelete.Add(mapping.GeminiFileName);
                        }
                    }
                }

                // A chunk where every file failed points to an account-level problem
                // (e.g. File API storage full, quota, key) — stop instead of downloading the rest
                if (chunkMappingCount == 0 && uploadResponse.Errors.Count > 0)
                {
                    authError = $"No files in chunk {i + 1}/{uploadChunks.Count} were uploaded to Gemini File API. " +
                                $"First error ({uploadResponse.Errors[0].FileName}): {uploadResponse.Errors[0].Error}";
                    Console.WriteLine(authError);
                    batchState.ErrorMessage = authError;
                    currentFileName = $"Error: {authError}";
                    batchState.CurrentStatusMessage = currentFileName;
                    StateHasChanged();
                    FinalizeAnalysisRun();
                    return;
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

            Console.WriteLine($"[JSONL DEBUG] Creating JSONL with {allFileMappings.Count} file mappings");

            var jsonlResponse = await AzureBatchService.CreateBatchJsonlAsync(
                allFileMappings,
                batchState.GeminiCacheName == null ? prompt : null,
                batchState.GeminiCacheName,
                batchState.GeminiModel,
                settings.AzureFunctionBaseUrl,
                currentBatchId!);

            if (!jsonlResponse.Success || string.IsNullOrEmpty(jsonlResponse.JsonlContent))
            {
                authError = $"Failed to create JSONL: {jsonlResponse.Error}";
                FinalizeAnalysisRun();
                return;
            }

            // Store line mapping for result parsing
            batchState.LineMapping = jsonlResponse.LineMapping?.Select(e => new LineMappingEntry
            {
                LineIndex = e.LineIndex,
                Key = e.Key,
                FileId = e.FileId,
                FileName = e.FileName,
                GeminiFileUri = e.GeminiFileUri
            }).ToList();

            Console.WriteLine($"[JSONL] Stored {jsonlResponse.LineMapping?.Count ?? 0} line mappings");

            // Phase 4: Submit batch job
            batchState.CurrentPhase = TrueBatchPhase.SubmittingBatch;
            currentFileName = "Submitting batch job to Gemini...";
            batchState.CurrentStatusMessage = currentFileName;
            StateHasChanged();

            var submitResponse = await AzureBatchService.SubmitBatchJobAsync(
                jsonlResponse.JsonlContent,
                settings.GeminiApiKey,
                batchState.GeminiModel,
                settings.AzureFunctionBaseUrl,
                currentBatchId!);

            jsonlFileName = submitResponse.JsonlFileUri;

            if (!submitResponse.Success || string.IsNullOrEmpty(submitResponse.GeminiBatchName))
            {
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

            var responsesFile = await PollTrueBatchStatusAsync(submitResponse.GeminiBatchName, currentBatchId!);
            if (!string.IsNullOrEmpty(responsesFile))
            {
                geminiFilesToDelete.Add(responsesFile);
            }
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
            await CleanupTrueBatchResourcesAsync(batchState?.Status?.BatchId, geminiFilesToDelete, jsonlFileName, geminiCacheName);
            FinalizeAnalysisRun();
            StateHasChanged();
        }
    }

    // Files deleted per cleanup call, so each call stays within the managed API timeout
    private const int CleanupChunkSize = 50;

    /// <summary>
    /// Cleans up true batch resources (uploaded files, JSONL, batch output file, context cache)
    /// </summary>
    private async Task CleanupTrueBatchResourcesAsync(
        string? batchId,
        List<string> geminiFileNames,
        string? jsonlFileName,
        string? geminiCacheName)
    {
        if (geminiFileNames.Count == 0 && string.IsNullOrEmpty(jsonlFileName) && string.IsNullOrEmpty(geminiCacheName))
        {
            return;
        }

        Console.WriteLine($"Cleaning up true batch resources for batch: {batchId} ({geminiFileNames.Count} file(s))");

        var chunks = geminiFileNames.Chunk(CleanupChunkSize).ToList();
        if (chunks.Count == 0)
        {
            chunks.Add([]);
        }

        for (int i = 0; i < chunks.Count; i++)
        {
            var isLast = i == chunks.Count - 1;
            try
            {
                var response = await AzureBatchService.CleanupBatchAsync(
                    batchId ?? string.Empty,
                    settings.GeminiApiKey,
                    settings.AzureFunctionBaseUrl,
                    fileNames: chunks[i].ToList(),
                    jsonlFileUri: isLast ? jsonlFileName : null,
                    geminiCacheName: isLast ? geminiCacheName : null);

                if (!response.Success || response.Errors?.Count > 0)
                {
                    var detail = response.Error ?? string.Join("; ", response.Errors!);
                    Console.WriteLine($"Warning: cleanup chunk {i + 1}/{chunks.Count}: {detail}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: Failed to cleanup true batch resources: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Polls Azure Functions (which polls Gemini) for batch job completion
    /// </summary>
    /// <returns>The Gemini batch output file name once the job finished, otherwise null</returns>
    private async Task<string?> PollTrueBatchStatusAsync(string geminiBatchName, string batchId)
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
                var status = await AzureBatchService.GetBatchStatusAsync(geminiBatchName, settings.GeminiApiKey, settings.AzureFunctionBaseUrl);

                if (!status.Success)
                {
                    authError = $"Failed to poll batch status: {status.Error}";
                    break;
                }

                var batchJobState = status.Done
                    || status.State == "JOB_STATE_SUCCEEDED"
                    || status.State == "SUCCEEDED" || status.State == "BATCH_STATE_SUCCEEDED"
                    ? BatchJobState.Completed
                    : status.State == "JOB_STATE_FAILED" || status.State == "JOB_STATE_CANCELLED"
                        || status.State == "JOB_STATE_EXPIRED"
                        || status.State == "FAILED" || status.State == "BATCH_STATE_FAILED"
                        ? BatchJobState.Failed
                        : BatchJobState.Processing;

                batchState!.Status!.State = batchJobState;
                batchState.PollCount = pollCount;
                batchState.LastPolledAt = DateTime.UtcNow;

                var statsInfo = status.BatchStats != null
                    ? $" ({status.BatchStats.CompletedRequests}/{status.BatchStats.TotalRequests})"
                    : "";
                currentFileName = $"Batch status: {status.State ?? "unknown"}{statsInfo} (poll #{pollCount})";
                batchState.CurrentStatusMessage = currentFileName;
                elapsedTime = DateTime.UtcNow - (runStartTime ?? DateTime.UtcNow);
                StateHasChanged();

                if (status.Done ||
                    status.State == "JOB_STATE_SUCCEEDED" || status.State == "JOB_STATE_FAILED" ||
                    status.State == "JOB_STATE_CANCELLED" || status.State == "JOB_STATE_EXPIRED" ||
                    status.State == "SUCCEEDED" || status.State == "FAILED" ||
                    status.State == "BATCH_STATE_SUCCEEDED" || status.State == "BATCH_STATE_FAILED")
                {
                    Console.WriteLine($"[BatchPoll] Batch completed. Done={status.Done}, State={status.State}");
                    batchState.CurrentPhase = TrueBatchPhase.RetrievingResults;

                    var responsesFile = status.ResponsesFile;
                    Console.WriteLine($"[BatchPoll] ResponsesFile: {responsesFile}");

                    await GetTrueBatchResultsAsync(geminiBatchName, batchId, responsesFile);
                    return responsesFile;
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

        return null;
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

            var resultsResponse = await AzureBatchService.GetBatchResultsAsync(
                responsesFile ?? string.Empty,
                settings.GeminiApiKey,
                batchId,
                settings.AzureFunctionBaseUrl,
                batchState.LineMapping?.Select(e => new SharedModels.LineMappingEntry
                {
                    LineIndex = e.LineIndex,
                    Key = e.Key,
                    FileId = e.FileId,
                    FileName = e.FileName,
                    GeminiFileUri = e.GeminiFileUri
                }).ToList());

            if (!resultsResponse.Success)
            {
                authError = $"Failed to get batch results: {resultsResponse.Error}";
                return;
            }

            if (resultsResponse.Results.Count > 0 || resultsResponse.Errors.Count > 0)
            {
                var sharedFileMap = currentBatchFileMap?.ToDictionary(
                    kvp => kvp.Key,
                    kvp => new SharedModels.DriveFile
                    {
                        Id = kvp.Value.Id,
                        Name = kvp.Value.Name,
                        MimeType = kvp.Value.MimeType,
                        Size = kvp.Value.Size
                    }) ?? new Dictionary<string, SharedModels.DriveFile>();

                var (documentResults, documentErrors) = AzureBatchService.ParseBatchResults(resultsResponse, sharedFileMap);

                foreach (var docResult in documentResults)
                {
                    docResult.GeminiModel = batchState.GeminiModel;
                    if (currentBatchFileMap != null && currentBatchFileMap.TryGetValue(docResult.FileId, out var sourceFile))
                    {
                        docResult.SubFolder = sourceFile.FolderPath;
                    }
                }

                if (currentSchema?.EnablePostProcessing == true)
                {
                    foreach (var docResult in documentResults)
                    {
                        if (docResult.Analysis != null)
                        {
                            PostProcessingService.Apply(docResult.Analysis, currentSchema);
                        }
                    }
                }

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

            // Detect files that were sent but not returned in results
            missingBatchFiles = DetectMissingBatchFiles();
            if (missingBatchFiles.Count > 0)
            {
                Console.WriteLine($"[BatchResults] {missingBatchFiles.Count} file(s) sent but not returned in batch results");
            }

            batchState.CurrentPhase = TrueBatchPhase.Completed;

            // Auto-save results to local folder if configured (folder range runs save once per folder themselves)
            string saveStatus;
            if (results.Count > 0 && !isFolderRangeRunning)
            {
                var saved = await AutoSaveResultsAsync();
                saveStatus = saved
                    ? $" — Results saved to {settings.LocalSavePath}"
                    : " — Results not saved (no local folder selected)";
            }
            else
            {
                saveStatus = "";
            }

            currentFileName = $"Batch processing complete{saveStatus}";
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
    /// Prepares files for batch processing
    /// </summary>
    private async Task<List<DriveFile>?> PrepareFilesForBatchAsync(bool isRetry)
    {
        List<DriveFile> files;

        if (isRetry && pendingRetryFiles != null)
        {
            files = pendingRetryFiles;
            pendingRetryFiles = null;
            ResetForRetry("Retrying missing files (batch mode)...");
        }
        else if (isRetry)
        {
            files = GetRetryableFiles();
            ResetForRetry("Retrying failed files (batch mode)...");
        }
        else
        {
            files = [];
            ResetForFreshAnalysis("Resolving folder path...");
        }

        StateHasChanged();

        if (!isRetry)
        {
            // Resolve folder path to ID
            var folderPath = settings.UseSampling ? settings.RootFolderPath : GetAnalysisFolderPath();
            var folderId = await ResolveDriveFolderIdAsync(folderPath, "Drive folder path");
            if (folderId == null)
            {
                isProcessing = false;
                StateHasChanged();
                return null;
            }

            currentFileName = "Fetching file list...";
            StateHasChanged();

            files = await FetchFilesFromDriveAsync(folderId);
            totalFiles = files.Count;
        }

        return files;
    }

    private async Task<List<DriveFile>> FetchFilesFromDriveAsync(string folderId)
    {
        var specificNames = settings.SpecificFileNames?
            .Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.Trim())
            .Where(name => !string.IsNullOrEmpty(name))
            .ToList();

        if (specificNames?.Count > 0)
        {
            return await DriveService.GetFilesByNamesInFolderAsync(
                folderId,
                specificNames,
                AuthService.CurrentToken!.AccessToken);
        }

        if (settings.UseSampling)
        {
            return await DriveService.ListSampledFilesAsync(
                folderId,
                AuthService.CurrentToken!.AccessToken);
        }

        return await DriveService.ListPdfFilesInFolderAsync(
            folderId,
            AuthService.CurrentToken!.AccessToken,
            settings.MaxFilesToProcess > 0 ? settings.MaxFilesToProcess : null,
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
        pendingRetryFiles = null;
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

    /// <summary>
    /// Retries batch analysis for files that were sent but not returned in results.
    /// </summary>
    private async Task RetryMissingBatchFiles()
    {
        if (missingBatchFiles == null || missingBatchFiles.Count == 0) return;

        pendingRetryFiles = missingBatchFiles.ToList();
        missingBatchFiles = null;
        await StartBatchAnalysis(isRetry: true);
    }

    /// <summary>
    /// Detects files that were sent in the batch but received no result (neither success nor error).
    /// </summary>
    private List<DriveFile> DetectMissingBatchFiles()
    {
        return MissingBatchFilesDetector.Detect(currentBatchFileMap, results, errors);
    }

    private async Task CancelBatchProcessing()
    {
        folderRangeCancelRequested = true;
        batchCancellationTokenSource?.Cancel();
        StopBatchTimeoutTimer();
        ResetBatchState();
        FinalizeAnalysisRun();
        authError = "Batch processing cancelled";
        StateHasChanged();
    }

    /// <summary>
    /// Manually cancel all active Gemini batch jobs for the current API key.
    /// Use this to clean up stale/accumulated batches.
    /// </summary>
    private bool isCancellingAllBatches;

    private async Task CancelAllGeminiBatches()
    {
        if (string.IsNullOrEmpty(settings.GeminiApiKey) || string.IsNullOrEmpty(settings.AzureFunctionBaseUrl))
        {
            authError = "Gemini API key and Azure Function URL are required to cancel batches.";
            StateHasChanged();
            return;
        }

        isCancellingAllBatches = true;
        authError = string.Empty;
        StateHasChanged();

        try
        {
            var result = await AzureBatchService.CancelAllBatchesAsync(
                settings.GeminiApiKey, settings.AzureFunctionBaseUrl);

            authError = result.Success
                ? $"Cancelled {result.CancelledCount} batch job(s)."
                : $"Cancel all batches failed: {result.Error}";
        }
        catch (Exception ex)
        {
            authError = $"Cancel all batches error: {ex.Message}";
        }
        finally
        {
            isCancellingAllBatches = false;
            StateHasChanged();
        }
    }

    /// <summary>
    /// Manually delete every file stored in the Gemini File API for the current API key.
    /// Use this to free File API storage (20 GB per project) left by earlier runs.
    /// </summary>
    private bool isDeletingGeminiFiles;
    private int deletedGeminiFilesCount;

    private async Task DeleteAllGeminiFiles()
    {
        if (string.IsNullOrEmpty(settings.GeminiApiKey) || string.IsNullOrEmpty(settings.AzureFunctionBaseUrl))
        {
            authError = "Gemini API key and Azure Function URL are required to delete Gemini files.";
            StateHasChanged();
            return;
        }

        var confirmed = await JS.InvokeAsync<bool>("confirm",
            "Delete ALL files stored in the Gemini File API for this API key?\n\n" +
            "This includes files used by batch jobs still running in other sessions. Drive files are not affected.");
        if (!confirmed) return;

        isDeletingGeminiFiles = true;
        deletedGeminiFilesCount = 0;
        authError = string.Empty;
        StateHasChanged();

        int failedCount = 0;
        long deletedBytes = 0;

        try
        {
            while (true)
            {
                var result = await AzureBatchService.DeleteAllGeminiFilesAsync(
                    settings.GeminiApiKey, settings.AzureFunctionBaseUrl);

                if (!result.Success)
                {
                    authError = $"Delete Gemini files failed after deleting {deletedGeminiFilesCount} file(s): {result.Error}";
                    return;
                }

                deletedGeminiFilesCount += result.DeletedCount;
                failedCount += result.FailedCount;
                deletedBytes += result.DeletedBytes;
                StateHasChanged();

                // Stop when nothing is left, or when a page could not be deleted at all
                if (!result.HasMore || result.DeletedCount == 0) break;
            }

            var sizeGb = deletedBytes / (1024.0 * 1024 * 1024);
            authError = $"Deleted {deletedGeminiFilesCount} Gemini file(s) ({sizeGb:N2} GB)." +
                        (failedCount > 0 ? $" {failedCount} file(s) could not be deleted." : "");
        }
        catch (Exception ex)
        {
            authError = $"Delete Gemini files error: {ex.Message}";
        }
        finally
        {
            isDeletingGeminiFiles = false;
            StateHasChanged();
        }
    }

    private void DisposeBatch()
    {
        batchCancellationTokenSource?.Dispose();
        StopBatchTimeoutTimer();
    }
}
