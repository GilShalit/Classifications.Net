using System.Net.Http;
using System.Text.Json;
using Microsoft.JSInterop;
using Classifications.Net.Opus.Models;

namespace Classifications.Net.Opus.Services;

/// <summary>
/// Service for batch document analysis via Gemini Batch API
/// </summary>
public interface IBatchAnalyzerService
{
    /// <summary>
    /// Creates a context cache for the prompt to be reused across batch items
    /// </summary>
    Task<ContextCacheResponse> CreateContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        int ttlSeconds = 7200);
    
    /// <summary>
    /// Submits a batch of files for processing
    /// </summary>
    Task<BatchJobSubmissionResponse> SubmitBatchAsync(
        List<DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        string prompt,
        string? contextCacheId = null);
    
    /// <summary>
    /// Checks the status of a batch job
    /// </summary>
    Task<BatchJobStatus> CheckBatchStatusAsync(
        string batchId,
        string scriptUrl);
    
    /// <summary>
    /// Retrieves the results of a completed batch job
    /// </summary>
    Task<BatchJobResults> GetBatchResultsAsync(
        string batchId,
        string scriptUrl);
    
    /// <summary>
    /// Cleans up batch data from storage after processing is complete
    /// </summary>
    Task<BatchCleanupResponse> CleanupBatchAsync(
        string batchId,
        string? contextCacheId,
        string? geminiApiKey,
        string scriptUrl);
    
    /// <summary>
    /// Parses batch results into DocumentResult and DocumentError lists
    /// </summary>
    (List<DocumentResult> Results, List<DocumentError> Errors) ParseBatchResults(
        BatchJobResults batchResults,
        Dictionary<string, DriveFile> fileMap);

    #region Chunk-Based Processing Methods

    /// <summary>
    /// Creates a context cache for chunk-based processing using the new GAS script
    /// </summary>
    Task<ChunkContextCacheResponse> CreateChunkContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        int ttlSeconds = 7200);

    /// <summary>
    /// Processes a single chunk of files (up to 10 files)
    /// </summary>
    Task<ChunkProcessingResponse> ProcessChunkAsync(
        List<DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        string? geminiCacheName,
        string? prompt,
        int chunkIndex,
        int totalChunks);

    /// <summary>
    /// Deletes a context cache from Gemini servers
    /// </summary>
    Task<DeleteContextCacheResponse> DeleteContextCacheAsync(
        string geminiCacheName,
        string geminiApiKey,
        string scriptUrl);

    /// <summary>
    /// Parses chunk results into DocumentResult and DocumentError lists
    /// </summary>
    (List<DocumentResult> Results, List<DocumentError> Errors) ParseChunkResults(
        ChunkProcessingResponse chunkResponse,
        Dictionary<string, DriveFile> fileMap);

    #endregion

    #region True Batch Processing Methods

    /// <summary>
    /// Creates a context cache for true batch processing
    /// </summary>
    Task<ContextCacheResponse> CreateTrueBatchContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        int ttlSeconds = 7200);

    /// <summary>
    /// Uploads files from Google Drive to Gemini File API
    /// </summary>
    Task<TrueBatchFileUploadResponse> UploadFilesToGeminiAsync(
        List<DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string scriptUrl,
        string? batchId = null,
        int chunkIndex = 0);

    /// <summary>
    /// Creates a JSONL file with file references and cachedContent
    /// </summary>
    Task<TrueBatchJsonlResponse> CreateBatchJsonlAsync(
        Dictionary<string, TrueBatchFileMapping> fileMappings,
        string? prompt,
        string? geminiCacheName,
        string geminiModel,
        string scriptUrl,
        string batchId);

    /// <summary>
    /// Submits a batch job to Gemini Batch API
    /// </summary>
    Task<TrueBatchSubmissionResponse> SubmitTrueBatchJobAsync(
        string jsonlContent,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        string batchId);

    /// <summary>
    /// Polls Gemini Batch API directly for batch job status
    /// </summary>
    Task<GeminiBatchStatus> PollGeminiBatchStatusAsync(
        string geminiBatchName,
        string geminiApiKey);

    /// <summary>
    /// Gets batch results from Gemini Batch API
    /// </summary>
    Task<GeminiBatchResultsResponse> GetGeminiBatchResultsAsync(
        string geminiBatchName,
        string geminiApiKey,
        string batchId);

    /// <summary>
    /// Gets batch results via GAS script (needed for file mapping access)
    /// </summary>
    Task<GeminiBatchResultsResponse> GetGeminiBatchResultsViaScriptAsync(
        string geminiBatchName,
        string geminiApiKey,
        string batchId,
        string scriptUrl);

    /// <summary>
    /// Gets batch results directly from Gemini File API (no GAS dependency)
    /// </summary>
    Task<GeminiBatchResultsResponse> GetBatchResultsDirectAsync(
        string responsesFile,
        string geminiApiKey,
        string batchId,
        List<LineMappingEntry> lineMapping);

    /// <summary>
    /// Cleans up uploaded files from Gemini File API
    /// </summary>
    Task<TrueBatchCleanupResponse> CleanupGeminiBatchFilesAsync(
        string batchId,
        string geminiApiKey,
        string scriptUrl);

    #endregion
}

public class BatchAnalyzerService : IBatchAnalyzerService
{
    private readonly IJSRuntime _jsRuntime;
    private readonly IGeminiResponseParserService _parserService;
    private readonly JsonSerializerOptions _jsonOptions;

    public BatchAnalyzerService(IJSRuntime jsRuntime, IGeminiResponseParserService parserService)
    {
        _jsRuntime = jsRuntime;
        _parserService = parserService;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    public async Task<ContextCacheResponse> CreateContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        int ttlSeconds = 7200)
    {
        try
        {
            var payload = new
            {
                action = "createCache",
                prompt = prompt,
                geminiApiKey = geminiApiKey,
                geminiModel = geminiModel,
                ttlSeconds = ttlSeconds
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<ContextCacheResponse>(response, _jsonOptions);
            
            return result ?? new ContextCacheResponse
            {
                Success = false,
                Error = "Failed to parse context cache response"
            };
        }
        catch (Exception ex)
        {
            return new ContextCacheResponse
            {
                Success = false,
                Error = $"Exception creating context cache: {ex.Message}"
            };
        }
    }

    public async Task<BatchJobSubmissionResponse> SubmitBatchAsync(
        List<DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        string prompt,
        string? contextCacheId = null)
    {
        try
        {
            var batchFiles = files.Select(f => new
            {
                fileId = f.Id,
                fileName = f.Name,
                fileSize = f.Size
            }).ToList();

            var payload = new
            {
                action = "submitBatch",
                files = batchFiles,
                accessToken = accessToken,
                geminiApiKey = geminiApiKey,
                geminiModel = geminiModel,
                prompt = prompt,
                contextCacheId = contextCacheId
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<BatchJobSubmissionResponse>(response, _jsonOptions);
            
            return result ?? new BatchJobSubmissionResponse
            {
                Success = false,
                Error = "Failed to parse batch submission response"
            };
        }
        catch (Exception ex)
        {
            return new BatchJobSubmissionResponse
            {
                Success = false,
                Error = $"Exception submitting batch: {ex.Message}"
            };
        }
    }

    public async Task<BatchJobStatus> CheckBatchStatusAsync(
        string batchId,
        string scriptUrl)
    {
        try
        {
            var payload = new
            {
                action = "checkStatus",
                batchId = batchId
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<BatchJobStatus>(response, _jsonOptions);
            
            return result ?? new BatchJobStatus
            {
                Success = false,
                BatchId = batchId,
                State = BatchJobState.Failed,
                Error = "Failed to parse batch status response"
            };
        }
        catch (Exception ex)
        {
            return new BatchJobStatus
            {
                Success = false,
                BatchId = batchId,
                State = BatchJobState.Failed,
                Error = $"Exception checking batch status: {ex.Message}"
            };
        }
    }

    public async Task<BatchJobResults> GetBatchResultsAsync(
        string batchId,
        string scriptUrl)
    {
        try
        {
            var payload = new
            {
                action = "getResults",
                batchId = batchId
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<BatchJobResults>(response, _jsonOptions);
            
            return result ?? new BatchJobResults
            {
                Success = false,
                BatchId = batchId,
                Error = "Failed to parse batch results response"
            };
        }
        catch (Exception ex)
        {
            return new BatchJobResults
            {
                Success = false,
                BatchId = batchId,
                Error = $"Exception fetching batch results: {ex.Message}"
            };
        }
    }

    public async Task<BatchCleanupResponse> CleanupBatchAsync(
        string batchId,
        string? contextCacheId,
        string? geminiApiKey,
        string scriptUrl)
    {
        try
        {
            var payload = new
            {
                action = "cleanupBatch",
                batchId = batchId,
                contextCacheId = contextCacheId,
                geminiApiKey = geminiApiKey
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<BatchCleanupResponse>(response, _jsonOptions);
            
            return result ?? new BatchCleanupResponse
            {
                Success = false,
                Error = "Failed to parse cleanup response"
            };
        }
        catch (Exception ex)
        {
            return new BatchCleanupResponse
            {
                Success = false,
                Error = $"Exception cleaning up batch: {ex.Message}"
            };
        }
    }

    public (List<DocumentResult> Results, List<DocumentError> Errors) ParseBatchResults(
        BatchJobResults batchResults,
        Dictionary<string, DriveFile> fileMap)
    {
        var documentResults = new List<DocumentResult>();
        var documentErrors = new List<DocumentError>();

        // Process successful results
        foreach (var result in batchResults.Results)
        {
            if (string.IsNullOrEmpty(result.RawText))
            {
                documentErrors.Add(new DocumentError
                {
                    FileId = result.FileId,
                    FileName = result.FileName,
                    Error = "No analysis text returned from Gemini",
                    OccurredAt = result.ProcessedAt
                });
                continue;
            }

            var (analysis, parseError) = _parserService.TryParseDynamicAnalysis(result.RawText);
            
            if (analysis != null)
            {
                var docResult = new DocumentResult
                {
                    FileId = result.FileId,
                    FileName = result.FileName,
                    Analysis = analysis,
                    RawJson = result.RawText,
                    ProcessedAt = result.ProcessedAt
                };

                // Add file size if available from the file map
                if (fileMap.TryGetValue(result.FileId, out var driveFile) && 
                    long.TryParse(driveFile.Size, out var bytes))
                {
                    docResult.FileSizeMB = Math.Round(bytes / (1024.0 * 1024.0), 1);
                }

                documentResults.Add(docResult);
            }
            else
            {
                documentErrors.Add(new DocumentError
                {
                    FileId = result.FileId,
                    FileName = result.FileName,
                    Error = $"Failed to parse Gemini response: {parseError}",
                    RawResponse = result.RawText,
                    OccurredAt = result.ProcessedAt
                });
            }
        }

        // Process batch-level errors
        foreach (var error in batchResults.Errors)
        {
            documentErrors.Add(new DocumentError
            {
                FileId = error.FileId,
                FileName = error.FileName,
                Error = error.Error,
                OccurredAt = DateTime.UtcNow
            });
        }

        return (documentResults, documentErrors);
    }

    #region Chunk-Based Processing Implementation

    public async Task<ChunkContextCacheResponse> CreateChunkContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        int ttlSeconds = 7200)
    {
        try
        {
            var payload = new
            {
                action = "createContextCache",
                prompt = prompt,
                geminiApiKey = geminiApiKey,
                geminiModel = geminiModel,
                ttlSeconds = ttlSeconds
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<ChunkContextCacheResponse>(response, _jsonOptions);
            
            return result ?? new ChunkContextCacheResponse
            {
                Success = false,
                Error = "Failed to parse context cache response"
            };
        }
        catch (Exception ex)
        {
            return new ChunkContextCacheResponse
            {
                Success = false,
                Error = $"Exception creating context cache: {ex.Message}"
            };
        }
    }

    public async Task<ChunkProcessingResponse> ProcessChunkAsync(
        List<DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        string? geminiCacheName,
        string? prompt,
        int chunkIndex,
        int totalChunks)
    {
        try
        {
            var chunkFiles = files.Select(f => new
            {
                fileId = f.Id,
                fileName = f.Name,
                fileSize = f.Size
            }).ToList();

            var payload = new
            {
                action = "processChunk",
                files = chunkFiles,
                accessToken = accessToken,
                geminiApiKey = geminiApiKey,
                geminiModel = geminiModel,
                geminiCacheName = geminiCacheName,
                prompt = prompt,
                chunkIndex = chunkIndex,
                totalChunks = totalChunks
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<ChunkProcessingResponse>(response, _jsonOptions);
            
            return result ?? new ChunkProcessingResponse
            {
                Success = false,
                ChunkIndex = chunkIndex,
                TotalChunks = totalChunks,
                Error = "Failed to parse chunk processing response"
            };
        }
        catch (Exception ex)
        {
            return new ChunkProcessingResponse
            {
                Success = false,
                ChunkIndex = chunkIndex,
                TotalChunks = totalChunks,
                Error = $"Exception processing chunk: {ex.Message}"
            };
        }
    }

    public async Task<DeleteContextCacheResponse> DeleteContextCacheAsync(
        string geminiCacheName,
        string geminiApiKey,
        string scriptUrl)
    {
        try
        {
            var payload = new
            {
                action = "deleteContextCache",
                geminiCacheName = geminiCacheName,
                geminiApiKey = geminiApiKey
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<DeleteContextCacheResponse>(response, _jsonOptions);
            
            return result ?? new DeleteContextCacheResponse
            {
                Success = false,
                Error = "Failed to parse delete cache response"
            };
        }
        catch (Exception ex)
        {
            return new DeleteContextCacheResponse
            {
                Success = false,
                Error = $"Exception deleting context cache: {ex.Message}"
            };
        }
    }

    public (List<DocumentResult> Results, List<DocumentError> Errors) ParseChunkResults(
        ChunkProcessingResponse chunkResponse,
        Dictionary<string, DriveFile> fileMap)
    {
        var documentResults = new List<DocumentResult>();
        var documentErrors = new List<DocumentError>();

        // Process successful results
        foreach (var result in chunkResponse.Results)
        {
            if (string.IsNullOrEmpty(result.RawText))
            {
                documentErrors.Add(new DocumentError
                {
                    FileId = result.FileId,
                    FileName = result.FileName,
                    Error = "No analysis text returned from Gemini",
                    OccurredAt = result.ProcessedAt
                });
                continue;
            }

            var (analysis, parseError) = _parserService.TryParseDynamicAnalysis(result.RawText);
            
            if (analysis != null)
            {
                var docResult = new DocumentResult
                {
                    FileId = result.FileId,
                    FileName = result.FileName,
                    Analysis = analysis,
                    RawJson = result.RawText,
                    ProcessedAt = result.ProcessedAt
                };

                // Add file size if available from the file map
                if (fileMap.TryGetValue(result.FileId, out var driveFile) && 
                    long.TryParse(driveFile.Size, out var bytes))
                {
                    docResult.FileSizeMB = Math.Round(bytes / (1024.0 * 1024.0), 1);
                }

                documentResults.Add(docResult);
            }
            else
            {
                documentErrors.Add(new DocumentError
                {
                    FileId = result.FileId,
                    FileName = result.FileName,
                    Error = $"Failed to parse Gemini response: {parseError}",
                    RawResponse = result.RawText,
                    OccurredAt = result.ProcessedAt
                });
            }
        }

        // Process chunk-level errors
        foreach (var error in chunkResponse.Errors)
        {
            documentErrors.Add(new DocumentError
            {
                FileId = error.FileId,
                FileName = error.FileName,
                Error = error.Error,
                OccurredAt = DateTime.UtcNow
            });
        }

        return (documentResults, documentErrors);
    }

    #endregion

    #region True Batch Processing Methods

    /// <summary>
    /// Creates a context cache for true batch processing
    /// </summary>
    public async Task<ContextCacheResponse> CreateTrueBatchContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        int ttlSeconds = 7200)
    {
        try
        {
            var payload = new
            {
                action = "createContextCache",
                prompt = prompt,
                geminiApiKey = geminiApiKey,
                geminiModel = geminiModel,
                ttlSeconds = ttlSeconds
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<ContextCacheResponse>(response, _jsonOptions);
            
            return result ?? new ContextCacheResponse
            {
                Success = false,
                Error = "Failed to parse context cache response"
            };
        }
        catch (Exception ex)
        {
            return new ContextCacheResponse
            {
                Success = false,
                Error = $"Exception creating context cache: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Uploads files from Google Drive to Gemini File API
    /// </summary>
    public async Task<TrueBatchFileUploadResponse> UploadFilesToGeminiAsync(
        List<DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string scriptUrl,
        string? batchId = null,
        int chunkIndex = 0)
    {
        try
        {
            var batchFiles = files.Select(f => new
            {
                fileId = f.Id,
                fileName = f.Name,
                fileSize = f.Size
            }).ToList();

            var payload = new
            {
                action = "uploadFilesToGemini",
                files = batchFiles,
                accessToken = accessToken,
                geminiApiKey = geminiApiKey,
                batchId = batchId,
                chunkIndex = chunkIndex
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<TrueBatchFileUploadResponse>(response, _jsonOptions);
            
            return result ?? new TrueBatchFileUploadResponse
            {
                Success = false,
                Error = "Failed to parse file upload response"
            };
        }
        catch (Exception ex)
        {
            return new TrueBatchFileUploadResponse
            {
                Success = false,
                Error = $"Exception uploading files: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Creates a JSONL file with file references and cachedContent
    /// </summary>
    public async Task<TrueBatchJsonlResponse> CreateBatchJsonlAsync(
        Dictionary<string, TrueBatchFileMapping> fileMappings,
        string? prompt,
        string? geminiCacheName,
        string geminiModel,
        string scriptUrl,
        string batchId)
    {
        try
        {
            var payload = new
            {
                action = "createBatchJsonl",
                fileMappings = fileMappings,
                prompt = prompt,
                geminiCacheName = geminiCacheName,
                geminiModel = geminiModel,
                batchId = batchId
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<TrueBatchJsonlResponse>(response, _jsonOptions);
            
            return result ?? new TrueBatchJsonlResponse
            {
                Success = false,
                Error = "Failed to parse JSONL creation response"
            };
        }
        catch (Exception ex)
        {
            return new TrueBatchJsonlResponse
            {
                Success = false,
                Error = $"Exception creating JSONL: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Submits a batch job to Gemini Batch API
    /// </summary>
    public async Task<TrueBatchSubmissionResponse> SubmitTrueBatchJobAsync(
        string jsonlContent,
        string geminiApiKey,
        string geminiModel,
        string scriptUrl,
        string batchId)
    {
        try
        {
            var payload = new
            {
                action = "submitBatchJob",
                jsonlContent = jsonlContent,
                geminiApiKey = geminiApiKey,
                geminiModel = geminiModel,
                batchId = batchId
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<TrueBatchSubmissionResponse>(response, _jsonOptions);
            
            return result ?? new TrueBatchSubmissionResponse
            {
                Success = false,
                Error = "Failed to parse batch submission response"
            };
        }
        catch (Exception ex)
        {
            return new TrueBatchSubmissionResponse
            {
                Success = false,
                Error = $"Exception submitting batch job: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Polls Gemini Batch API directly for batch job status
    /// </summary>
    public async Task<GeminiBatchStatus> PollGeminiBatchStatusAsync(
        string geminiBatchName,
        string geminiApiKey)
    {
        try
        {
            // Call Gemini Batch API directly from C#
            using var httpClient = new HttpClient();
            var url = $"https://generativelanguage.googleapis.com/v1beta/{geminiBatchName}?key={geminiApiKey}";
            
            var response = await httpClient.GetAsync(url);
            var responseText = await response.Content.ReadAsStringAsync();
            
            // Debug logging - increased length to see full response
            Console.WriteLine($"[BatchPoll] URL: {url}");
            Console.WriteLine($"[BatchPoll] Status: {response.StatusCode}, Response length: {responseText.Length}");
            Console.WriteLine($"[BatchPoll] Full Response: {responseText}");
            
            if (!response.IsSuccessStatusCode)
            {
                return new GeminiBatchStatus
                {
                    Success = false,
                    Error = $"HTTP {response.StatusCode}: {responseText}"
                };
            }
            
            var batchStatus = JsonSerializer.Deserialize<GeminiBatchStatus>(responseText, _jsonOptions);
            
            if (batchStatus == null)
            {
                return new GeminiBatchStatus
                {
                    Success = false,
                    Error = "Failed to parse batch status response"
                };
            }
            
            // Log parsed state info
            var stats = batchStatus.Metadata?.BatchStats;
            Console.WriteLine($"[BatchPoll] Parsed: Done={batchStatus.Done}, State={batchStatus.State}, " +
                $"Stats: Total={stats?.TotalRequests ?? 0}, Pending={stats?.PendingRequests ?? 0}, " +
                $"Completed={stats?.CompletedRequests ?? 0}, Failed={stats?.FailedRequests ?? 0}");
            
            batchStatus.Success = true;
            batchStatus.GeminiBatchName = geminiBatchName;
            
            return batchStatus;
        }
        catch (Exception ex)
        {
            return new GeminiBatchStatus
            {
                Success = false,
                Error = $"Exception polling batch status: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Gets batch results from Gemini Batch API
    /// Note: This may need to download output file depending on API implementation
    /// </summary>
    public async Task<GeminiBatchResultsResponse> GetGeminiBatchResultsAsync(
        string geminiBatchName,
        string geminiApiKey,
        string batchId)
    {
        try
        {
            // Get the script URL from the current context - we need to pass it
            // For now, this method requires the script URL to be passed through a different path
            // The caller should use the GAS script to get results since it has access to file mappings
            
            // First check status directly
            var status = await PollGeminiBatchStatusAsync(geminiBatchName, geminiApiKey);
            
            if (!status.Success)
            {
                return new GeminiBatchResultsResponse
                {
                    Success = false,
                    BatchId = batchId,
                    Error = status.Error?.ToString() ?? "Failed to get batch status"
                };
            }
            
            if (status.State != "JOB_STATE_SUCCEEDED" && status.State != "SUCCEEDED" && 
                status.State != "JOB_STATE_FAILED" && status.State != "FAILED" &&
                status.State != "BATCH_STATE_SUCCEEDED" && status.State != "BATCH_STATE_FAILED")
            {
                return new GeminiBatchResultsResponse
                {
                    Success = true,
                    BatchId = batchId,
                    GeminiBatchName = geminiBatchName,
                    State = status.State,
                    Message = $"Batch job is still {status.State}"
                };
            }
            
            // Return status - actual result fetching will be done via GAS script
            // because it needs access to file mappings stored in script properties
            return new GeminiBatchResultsResponse
            {
                Success = true,
                BatchId = batchId,
                GeminiBatchName = geminiBatchName,
                State = status.State,
                Message = "Use GetGeminiBatchResultsViaScriptAsync to retrieve results"
            };
        }
        catch (Exception ex)
        {
            return new GeminiBatchResultsResponse
            {
                Success = false,
                BatchId = batchId,
                Error = $"Exception getting batch results: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Gets batch results via GAS script (needed for file mapping access)
    /// </summary>
    public async Task<GeminiBatchResultsResponse> GetGeminiBatchResultsViaScriptAsync(
        string geminiBatchName,
        string geminiApiKey,
        string batchId,
        string scriptUrl)
    {
        try
        {
            var payload = new
            {
                action = "getBatchResults",
                geminiBatchName = geminiBatchName,
                geminiApiKey = geminiApiKey,
                batchId = batchId
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<GeminiBatchResultsResponse>(response, _jsonOptions);
            
            return result ?? new GeminiBatchResultsResponse
            {
                Success = false,
                BatchId = batchId,
                Error = "Failed to parse batch results response"
            };
        }
        catch (Exception ex)
        {
            return new GeminiBatchResultsResponse
            {
                Success = false,
                BatchId = batchId,
                Error = $"Exception getting batch results: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Gets batch results directly from Gemini File API without GAS dependency
    /// </summary>
    public async Task<GeminiBatchResultsResponse> GetBatchResultsDirectAsync(
        string responsesFile,
        string geminiApiKey,
        string batchId,
        List<LineMappingEntry> lineMapping)
    {
        try
        {
            using var httpClient = new HttpClient();
        
            // Use the :download action endpoint to bypass the 40-character file ID validation bug
            // Format: files/batch-xxx:download instead of files/batch-xxx
            var url = $"https://generativelanguage.googleapis.com/v1beta/{responsesFile}:download?alt=media";
            
            // Use header-based auth instead of query parameter
            httpClient.DefaultRequestHeaders.Add("x-goog-api-key", geminiApiKey);            
            Console.WriteLine($"[BatchResults] Downloading results from: {responsesFile}");
            
            var response = await httpClient.GetAsync(url);
            var content = await response.Content.ReadAsStringAsync();
            
            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[BatchResults] Failed to download: {response.StatusCode} - {content}");
                return new GeminiBatchResultsResponse
                {
                    Success = false,
                    BatchId = batchId,
                    Error = $"Failed to download results: {response.StatusCode} - {content.Substring(0, Math.Min(200, content.Length))}"
                };
            }
            
            Console.WriteLine($"[BatchResults] Downloaded {content.Length} bytes");
            
            // Parse JSONL content
            var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var results = new List<BatchFileResult>();
            var errors = new List<BatchFileError>();
            
            Console.WriteLine($"[BatchResults] Parsing {lines.Length} result lines with {lineMapping?.Count ?? 0} mappings");
            
            for (int i = 0; i < lines.Length; i++)
            {
                // Get file info from line mapping
                var mapping = lineMapping != null && i < lineMapping.Count ? lineMapping[i] : null;
                var fileId = mapping?.FileId ?? $"line-{i}";
                var fileName = mapping?.FileName ?? "unknown";
                
                try
                {
                    using var doc = JsonDocument.Parse(lines[i]);
                    var root = doc.RootElement;
                    
                    // Check for error in response
                    if (root.TryGetProperty("error", out var errorProp))
                    {
                        var errorMessage = errorProp.TryGetProperty("message", out var msgProp) 
                            ? msgProp.GetString() 
                            : errorProp.GetRawText();
                        
                        errors.Add(new BatchFileError
                        {
                            FileId = fileId,
                            FileName = fileName,
                            Error = errorMessage ?? "Unknown error"
                        });
                        continue;
                    }
                    
                    // Extract text from GenerateContentResponse structure
                    var rawText = ExtractTextFromBatchResponse(root);
                    
                    if (rawText != null)
                    {
                        results.Add(new BatchFileResult
                        {
                            FileId = fileId,
                            FileName = fileName,
                            RawText = rawText,
                            ProcessedAt = DateTime.UtcNow
                        });
                    }
                    else
                    {
                        errors.Add(new BatchFileError
                        {
                            FileId = fileId,
                            FileName = fileName,
                            Error = "No text content in response"
                        });
                    }
                }
                catch (JsonException ex)
                {
                    Console.WriteLine($"[BatchResults] JSON parse error for line {i}: {ex.Message}");
                    errors.Add(new BatchFileError
                    {
                        FileId = fileId,
                        FileName = fileName,
                        Error = $"JSON parse error: {ex.Message}"
                    });
                }
            }
            
            Console.WriteLine($"[BatchResults] Parsed {results.Count} results, {errors.Count} errors");
            
            return new GeminiBatchResultsResponse
            {
                Success = true,
                BatchId = batchId,
                Results = results,
                Errors = errors,
                State = "SUCCEEDED"
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BatchResults] Exception: {ex.Message}");
            return new GeminiBatchResultsResponse
            {
                Success = false,
                BatchId = batchId,
                Error = $"Exception getting batch results: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Extracts text content from a Gemini GenerateContentResponse
    /// </summary>
    private static string? ExtractTextFromBatchResponse(JsonElement root)
    {
        try
        {
            // Standard GenerateContentResponse structure: candidates[0].content.parts[0].text
            if (root.TryGetProperty("candidates", out var candidates) && 
                candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (candidate.TryGetProperty("content", out var contentProp) &&
                    contentProp.TryGetProperty("parts", out var parts) &&
                    parts.GetArrayLength() > 0)
                {
                    var part = parts[0];
                    if (part.TryGetProperty("text", out var textProp))
                    {
                        return textProp.GetString();
                    }
                }
            }
            
            // Try alternative structures
            if (root.TryGetProperty("text", out var directText))
            {
                return directText.GetString();
            }
            
            if (root.TryGetProperty("content", out var directContent))
            {
                return directContent.ValueKind == JsonValueKind.String 
                    ? directContent.GetString() 
                    : directContent.GetRawText();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BatchResults] Error extracting text: {ex.Message}");
        }
        
        return null;
    }

    /// <summary>
    /// Cleans up uploaded files from Gemini File API
    /// </summary>
    public async Task<TrueBatchCleanupResponse> CleanupGeminiBatchFilesAsync(
        string batchId,
        string geminiApiKey,
        string scriptUrl)
    {
        try
        {
            var payload = new
            {
                action = "cleanupBatchFiles",
                batchId = batchId,
                geminiApiKey = geminiApiKey
            };

            var response = await _jsRuntime.InvokeAsync<JsonElement>("callBatchAppsScript", scriptUrl, payload);
            var result = JsonSerializer.Deserialize<TrueBatchCleanupResponse>(response, _jsonOptions);
            
            return result ?? new TrueBatchCleanupResponse
            {
                Success = false,
                Error = "Failed to parse cleanup response"
            };
        }
        catch (Exception ex)
        {
            return new TrueBatchCleanupResponse
            {
                Success = false,
                Error = $"Exception cleaning up batch files: {ex.Message}"
            };
        }
    }

    #endregion
}
