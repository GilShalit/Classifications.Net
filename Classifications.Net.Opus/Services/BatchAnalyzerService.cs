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
}
