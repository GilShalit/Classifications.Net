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
    private System.Timers.Timer? batchTimeoutTimer;

    /// <summary>
    /// Start batch processing mode
    /// </summary>
    private async Task StartBatchAnalysis(bool isRetry = false)
    {
        authError = null;
        isProcessing = true;
        runStartTime = DateTime.UtcNow;
        elapsedTime = TimeSpan.Zero;
        
        List<DriveFile> files = new();
        
        if (isRetry)
        {
            files = errors
                .Where(e => !e.Error.Contains("exceeds maximum file size", StringComparison.OrdinalIgnoreCase))
                .Select(e => new DriveFile 
                { 
                    Id = e.FileId, 
                    Name = e.FileName,
                    Size = "0"
                }).ToList();
            
            errors.Clear();
            fileProgressList.Clear();
            currentFileName = "Retrying failed files (batch mode)...";
        }
        else
        {
            results.Clear();
            errors.Clear();
            fileProgressList.Clear();
            processedCount = 0;
            totalFiles = 0;
            currentFileName = "Fetching file list...";
        }
        
        StateHasChanged();

        try
        {
            if (!isRetry)
            {
                var specificNames = settings.SpecificFileNames?
                    .Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(name => name.Trim())
                    .Where(name => !string.IsNullOrEmpty(name))
                    .ToList();

                if (specificNames?.Count > 0)
                {
                    files = await DriveService.GetFilesByNamesInFolderAsync(settings.DriveFolderId, specificNames, AuthService.CurrentToken!.AccessToken);
                }
                else
                {
                    files = await DriveService.ListPdfFilesInFolderAsync(
                        settings.DriveFolderId,
                        AuthService.CurrentToken!.AccessToken,
                        settings.MaxFilesToProcess,
                        settings.SkipFiles);
                }

                totalFiles = files.Count;
            }
            
            if (files.Count == 0)
            {
                authError = isRetry ? "No failed files to retry" : "No PDF files found in the specified folder";
                isProcessing = false;
                StateHasChanged();
                return;
            }

            // Filter out files that exceed size limit
            var validFiles = new List<DriveFile>();
            foreach (var file in files)
            {
                if (long.TryParse(file.Size, out var fileSizeBytes) && fileSizeBytes > MaxFileSizeBytes)
                {
                    var fileSizeMB = Math.Round(fileSizeBytes / (1024.0 * 1024.0), 1);
                    errors.Add(new DocumentError
                    {
                        FileId = file.Id,
                        FileName = file.Name,
                        Error = $"File size ({fileSizeMB} MB) exceeds maximum file size limit of 50 MB",
                        OccurredAt = DateTime.UtcNow
                    });
                }
                else
                {
                    validFiles.Add(file);
                }
            }

            if (validFiles.Count == 0)
            {
                authError = "All files exceed the size limit";
                isProcessing = false;
                StateHasChanged();
                return;
            }

            currentBatchFileMap = validFiles.ToDictionary(f => f.Id, f => f);

            var prompt = currentSchema != null 
                ? PromptGenerator.GeneratePrompt(currentSchema) 
                : throw new InvalidOperationException("No analysis schema loaded");

            // Initialize batch state early so progress panel shows immediately
            batchState = new BatchProcessingState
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
                    TotalFiles = validFiles.Count,
                    CompletedFiles = 0
                }
            };

            currentFileName = "Submitting batch...";
            StateHasChanged();

            // Create context cache if enabled
            string? contextCacheId = null;
            bool usesGeminiCache = false;
            string? cacheFallbackReason = null;
            
            if (settings.UseContextCaching)
            {
                currentFileName = "Creating context cache...";
                StateHasChanged();

                var cacheResponse = await BatchAnalyzerService.CreateContextCacheAsync(
                    prompt,
                    settings.GeminiApiKey,
                    settings.GeminiModel,
                    settings.GoogleAppsScriptBatchUrl,
                    settings.ContextCacheTtlSeconds);

                if (cacheResponse.Success)
                {
                    contextCacheId = cacheResponse.CacheId;
                    usesGeminiCache = cacheResponse.UsesGeminiCache;
                    cacheFallbackReason = cacheResponse.FallbackReason;
                    
                    // Update batch state with cache info
                    batchState.ContextCacheId = contextCacheId;
                    batchState.UsesGeminiCache = usesGeminiCache;
                    batchState.CacheFallbackReason = cacheFallbackReason;
                    
                    // Log cache status
                    if (!cacheResponse.UsesGeminiCache && !string.IsNullOrEmpty(cacheResponse.FallbackReason))
                    {
                        Console.WriteLine($"Gemini context caching not available, using local cache. Reason: {cacheResponse.FallbackReason}");
                    }
                    else if (cacheResponse.UsesGeminiCache)
                    {
                        Console.WriteLine($"Using Gemini server-side cache: {cacheResponse.GeminiCacheName}");
                    }
                }
                else
                {
                    Console.WriteLine($"Cache creation failed: {cacheResponse.Error}");
                }
            }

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
                authError = $"Batch submission failed: {batchResponse.Error}";
                isProcessing = false;
                batchState = null;
                StateHasChanged();
                return;
            }

            // Update batch state with actual batch ID
            batchState.BatchId = batchResponse.BatchId;
            batchState.Status!.BatchId = batchResponse.BatchId!;

            currentFileName = $"Batch submitted. Polling for results...";
            StateHasChanged();

            dotNetRef ??= DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("startBatchPolling", 
                batchResponse.BatchId, 
                settings.GoogleAppsScriptBatchUrl, 
                settings.BatchPollingIntervalMs,
                dotNetRef);

            StartBatchTimeoutTimer();
        }
        catch (Exception ex)
        {
            authError = $"Batch analysis failed: {ex.Message}";
            isProcessing = false;
            batchState = null;
            StateHasChanged();
        }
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
                batchState = null;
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

            batchState = null;
            currentBatchFileMap = null;
            isProcessing = false;
            currentFileName = null;

            await JS.InvokeVoidAsync("stopBatchPolling", status.BatchId);
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception ex)
        {
            authError = $"Error handling batch completion: {ex.Message}";
            isProcessing = false;
            batchState = null;
            await InvokeAsync(StateHasChanged);
        }
    }

    private void StartBatchTimeoutTimer()
    {
        StopBatchTimeoutTimer();
        
        batchTimeoutTimer = new System.Timers.Timer(settings.BatchTimeoutMinutes * 60 * 1000);
        batchTimeoutTimer.Elapsed += async (sender, e) =>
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
                    
                    batchState = null;
                    isProcessing = false;
                    StateHasChanged();
                }
            });
        };
        batchTimeoutTimer.AutoReset = false;
        batchTimeoutTimer.Start();
    }

    private void StopBatchTimeoutTimer()
    {
        if (batchTimeoutTimer != null)
        {
            batchTimeoutTimer.Stop();
            batchTimeoutTimer.Dispose();
            batchTimeoutTimer = null;
        }
    }

    private async Task CancelBatchProcessing()
    {
        if (batchState?.BatchId != null)
        {
            await JS.InvokeVoidAsync("stopBatchPolling", batchState.BatchId);
        }
        
        StopBatchTimeoutTimer();
        batchState = null;
        isProcessing = false;
        currentFileName = null;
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
