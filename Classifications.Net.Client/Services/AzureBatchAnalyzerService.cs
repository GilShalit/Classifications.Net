using System.Net.Http.Json;
using SharedApi = Classifications.Net.Shared.Api;
using Classifications.Net.Client.Models;
using SharedModels = Classifications.Net.Shared.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Service for batch document analysis via Azure Functions API
/// </summary>
public interface IAzureBatchAnalyzerService
{
    /// <summary>
    /// Creates a context cache for batch processing
    /// </summary>
    Task<SharedApi.CreateContextCacheResponse> CreateContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string apiBaseUrl,
        int ttlSeconds = 7200);

    /// <summary>
    /// Deletes a context cache
    /// </summary>
    Task<SharedApi.DeleteContextCacheResponse> DeleteContextCacheAsync(
        string geminiCacheName,
        string geminiApiKey,
        string apiBaseUrl);

    /// <summary>
    /// Uploads files to Gemini File API
    /// </summary>
    Task<SharedApi.UploadFilesToGeminiResponse> UploadFilesToGeminiAsync(
        List<SharedModels.DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string apiBaseUrl,
        string? batchId = null,
        int chunkIndex = 0);

    /// <summary>
    /// Creates JSONL content for batch processing
    /// </summary>
    Task<SharedApi.CreateBatchJsonlResponse> CreateBatchJsonlAsync(
        Dictionary<string, SharedModels.TrueBatchFileMapping> fileMappings,
        string? prompt,
        string? geminiCacheName,
        string geminiModel,
        string apiBaseUrl,
        string batchId);

    /// <summary>
    /// Submits batch job to Gemini
    /// </summary>
    Task<SharedApi.SubmitBatchJobResponse> SubmitBatchJobAsync(
        string jsonlContent,
        string geminiApiKey,
        string geminiModel,
        string apiBaseUrl,
        string batchId);

    /// <summary>
    /// Gets batch job status
    /// </summary>
    Task<SharedApi.GetBatchStatusResponse> GetBatchStatusAsync(
        string geminiBatchName,
        string geminiApiKey,
        string apiBaseUrl);

    /// <summary>
    /// Gets batch results
    /// </summary>
    Task<SharedApi.GetBatchResultsResponse> GetBatchResultsAsync(
        string responsesFile,
        string geminiApiKey,
        string batchId,
        string apiBaseUrl,
        List<SharedModels.LineMappingEntry>? lineMapping);

    /// <summary>
    /// Cleans up batch resources
    /// </summary>
    Task<SharedApi.CleanupBatchResponse> CleanupBatchAsync(
        string batchId,
        string geminiApiKey,
        string apiBaseUrl,
        List<string>? fileNames = null,
        string? jsonlFileUri = null,
        string? geminiCacheName = null);

    /// <summary>
    /// Cancels all active (non-terminal) Gemini batch jobs from prior sessions
    /// </summary>
    Task<SharedApi.CancelAllBatchesResponse> CancelAllBatchesAsync(
        string geminiApiKey,
        string apiBaseUrl);

    /// <summary>
    /// Deletes one page (up to 100) of files stored in the Gemini File API for the API key.
    /// Call repeatedly while the response's HasMore is true.
    /// </summary>
    Task<SharedApi.DeleteAllGeminiFilesResponse> DeleteAllGeminiFilesAsync(
        string geminiApiKey,
        string apiBaseUrl);

    /// <summary>
    /// Parses batch results into DocumentResult and DocumentError lists
    /// </summary>
    (List<DocumentResult> Results, List<DocumentError> Errors) ParseBatchResults(
        SharedApi.GetBatchResultsResponse batchResults,
        Dictionary<string, SharedModels.DriveFile> fileMap);
}

public class AzureBatchAnalyzerService : IAzureBatchAnalyzerService
{
    private readonly HttpClient _httpClient;
    private readonly IGeminiResponseParserService _parserService;

    public AzureBatchAnalyzerService(HttpClient httpClient, IGeminiResponseParserService parserService)
    {
        _httpClient = httpClient;
        _parserService = parserService;
    }

    public async Task<SharedApi.CreateContextCacheResponse> CreateContextCacheAsync(
        string prompt,
        string geminiApiKey,
        string geminiModel,
        string apiBaseUrl,
        int ttlSeconds = 7200)
    {
        try
        {
            var request = new SharedApi.CreateContextCacheRequest
            {
                Prompt = prompt,
                GeminiApiKey = geminiApiKey,
                GeminiModel = geminiModel,
                TtlSeconds = ttlSeconds
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/cache";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.CreateContextCacheResponse>();
            
            return result ?? new SharedApi.CreateContextCacheResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.CreateContextCacheResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.DeleteContextCacheResponse> DeleteContextCacheAsync(
        string geminiCacheName,
        string geminiApiKey,
        string apiBaseUrl)
    {
        try
        {
            var request = new SharedApi.DeleteContextCacheRequest
            {
                GeminiCacheName = geminiCacheName,
                GeminiApiKey = geminiApiKey
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/cache";
            var httpRequest = new HttpRequestMessage(HttpMethod.Delete, url)
            {
                Content = JsonContent.Create(request)
            };
            
            var response = await _httpClient.SendAsync(httpRequest);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.DeleteContextCacheResponse>();
            
            return result ?? new SharedApi.DeleteContextCacheResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.DeleteContextCacheResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.UploadFilesToGeminiResponse> UploadFilesToGeminiAsync(
        List<SharedModels.DriveFile> files,
        string accessToken,
        string geminiApiKey,
        string apiBaseUrl,
        string? batchId = null,
        int chunkIndex = 0)
    {
        try
        {
            var request = new SharedApi.UploadFilesToGeminiRequest
            {
                Files = files.Select(f => new SharedApi.BatchFileItem
                {
                    FileId = f.Id,
                    FileName = f.Name,
                    FileSize = f.Size
                }).ToList(),
                AccessToken = accessToken,
                GeminiApiKey = geminiApiKey,
                BatchId = batchId,
                ChunkIndex = chunkIndex
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/upload";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.UploadFilesToGeminiResponse>();
            
            return result ?? new SharedApi.UploadFilesToGeminiResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.UploadFilesToGeminiResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.CreateBatchJsonlResponse> CreateBatchJsonlAsync(
        Dictionary<string, SharedModels.TrueBatchFileMapping> fileMappings,
        string? prompt,
        string? geminiCacheName,
        string geminiModel,
        string apiBaseUrl,
        string batchId)
    {
        try
        {
            var request = new SharedApi.CreateBatchJsonlRequest
            {
                FileMappings = fileMappings.ToDictionary(
                    kvp => kvp.Key,
                    kvp => new SharedModels.TrueBatchFileMapping
                    {
                        FileId = kvp.Value.FileId,
                        FileName = kvp.Value.FileName,
                        GeminiFileUri = kvp.Value.GeminiFileUri,
                        GeminiFileName = kvp.Value.GeminiFileName
                    }),
                Prompt = prompt,
                GeminiCacheName = geminiCacheName,
                GeminiModel = geminiModel,
                BatchId = batchId
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/jsonl";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.CreateBatchJsonlResponse>();
            
            return result ?? new SharedApi.CreateBatchJsonlResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.CreateBatchJsonlResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.SubmitBatchJobResponse> SubmitBatchJobAsync(
        string jsonlContent,
        string geminiApiKey,
        string geminiModel,
        string apiBaseUrl,
        string batchId)
    {
        try
        {
            var request = new SharedApi.SubmitBatchJobRequest
            {
                JsonlContent = jsonlContent,
                GeminiApiKey = geminiApiKey,
                GeminiModel = geminiModel,
                BatchId = batchId
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/submit";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.SubmitBatchJobResponse>();
            
            return result ?? new SharedApi.SubmitBatchJobResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.SubmitBatchJobResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.GetBatchStatusResponse> GetBatchStatusAsync(
        string geminiBatchName,
        string geminiApiKey,
        string apiBaseUrl)
    {
        try
        {
            var request = new SharedApi.GetBatchStatusRequest
            {
                GeminiBatchName = geminiBatchName,
                GeminiApiKey = geminiApiKey
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/status";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.GetBatchStatusResponse>();
            
            return result ?? new SharedApi.GetBatchStatusResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.GetBatchStatusResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.GetBatchResultsResponse> GetBatchResultsAsync(
        string responsesFile,
        string geminiApiKey,
        string batchId,
        string apiBaseUrl,
        List<SharedModels.LineMappingEntry>? lineMapping)
    {
        try
        {
            var request = new SharedApi.GetBatchResultsRequest
            {
                ResponsesFile = responsesFile,
                GeminiApiKey = geminiApiKey,
                BatchId = batchId,
                LineMapping = lineMapping
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/results";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.GetBatchResultsResponse>();
            
            return result ?? new SharedApi.GetBatchResultsResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.GetBatchResultsResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.CleanupBatchResponse> CleanupBatchAsync(
        string batchId,
        string geminiApiKey,
        string apiBaseUrl,
        List<string>? fileNames = null,
        string? jsonlFileUri = null,
        string? geminiCacheName = null)
    {
        try
        {
            var request = new SharedApi.CleanupBatchRequest
            {
                BatchId = batchId,
                GeminiApiKey = geminiApiKey,
                FileNames = fileNames,
                JsonlFileUri = jsonlFileUri,
                GeminiCacheName = geminiCacheName
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/cleanup";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.CleanupBatchResponse>();
            
            return result ?? new SharedApi.CleanupBatchResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.CleanupBatchResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.CancelAllBatchesResponse> CancelAllBatchesAsync(
        string geminiApiKey,
        string apiBaseUrl)
    {
        try
        {
            var request = new SharedApi.CancelAllBatchesRequest
            {
                GeminiApiKey = geminiApiKey
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/cancel-all";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.CancelAllBatchesResponse>();

            return result ?? new SharedApi.CancelAllBatchesResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.CancelAllBatchesResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SharedApi.DeleteAllGeminiFilesResponse> DeleteAllGeminiFilesAsync(
        string geminiApiKey,
        string apiBaseUrl)
    {
        try
        {
            var request = new SharedApi.DeleteAllGeminiFilesRequest
            {
                GeminiApiKey = geminiApiKey
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/batch/delete-all-files";
            var response = await _httpClient.PostAsJsonAsync(url, request);
            var result = await response.Content.ReadFromJsonAsync<SharedApi.DeleteAllGeminiFilesResponse>();

            return result ?? new SharedApi.DeleteAllGeminiFilesResponse
            {
                Success = false,
                Error = "Failed to parse response"
            };
        }
        catch (Exception ex)
        {
            return new SharedApi.DeleteAllGeminiFilesResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public (List<DocumentResult> Results, List<DocumentError> Errors) ParseBatchResults(
        SharedApi.GetBatchResultsResponse batchResults,
        Dictionary<string, SharedModels.DriveFile> fileMap)
    {
        var documentResults = new List<DocumentResult>();
        var documentErrors = new List<DocumentError>();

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
}

