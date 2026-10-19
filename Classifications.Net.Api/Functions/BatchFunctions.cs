using System.Collections.Concurrent;
using System.Net;
using Classifications.Net.Api.Services;
using Classifications.Net.Shared.Api;
using Classifications.Net.Shared.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Functions;

/// <summary>
/// Azure Functions for batch document analysis operations
/// </summary>
public class BatchFunctions
{
    private readonly IGoogleDriveService _driveService;
    private readonly IGeminiBatchService _batchService;
    private readonly ILogger<BatchFunctions> _logger;

    public BatchFunctions(
        IGoogleDriveService driveService,
        IGeminiBatchService batchService,
        ILogger<BatchFunctions> logger)
    {
        _driveService = driveService;
        _batchService = batchService;
        _logger = logger;
    }

    #region Context Cache

    [Function("CreateContextCache")]
    public async Task<HttpResponseData> CreateContextCache(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/cache")] HttpRequestData req)
    {
        _logger.LogInformation("CreateContextCache function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<CreateContextCacheRequest>();
            
            if (request == null || string.IsNullOrEmpty(request.Prompt) || string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new CreateContextCacheResponse
                {
                    Success = false,
                    Error = "Missing required fields: prompt and geminiApiKey are required"
                });
            }
            
            var result = await _batchService.CreateContextCacheAsync(request);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in CreateContextCache function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new CreateContextCacheResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    [Function("DeleteContextCache")]
    public async Task<HttpResponseData> DeleteContextCache(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "batch/cache")] HttpRequestData req)
    {
        _logger.LogInformation("DeleteContextCache function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<DeleteContextCacheRequest>();
            
            if (request == null || string.IsNullOrEmpty(request.GeminiCacheName) || string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new DeleteContextCacheResponse
                {
                    Success = false,
                    Error = "Missing required fields: geminiCacheName and geminiApiKey are required"
                });
            }
            
            var result = await _batchService.DeleteContextCacheAsync(request);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in DeleteContextCache function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new DeleteContextCacheResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    #region File Upload

    [Function("UploadFilesToGemini")]
    public async Task<HttpResponseData> UploadFilesToGemini(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/upload")] HttpRequestData req)
    {
        _logger.LogInformation("UploadFilesToGemini function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<UploadFilesToGeminiRequest>();
            
            if (request == null || request.Files.Count == 0 || 
                string.IsNullOrEmpty(request.AccessToken) || 
                string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new UploadFilesToGeminiResponse
                {
                    Success = false,
                    Error = "Missing required fields: files, accessToken, and geminiApiKey are required"
                });
            }
            
            var fileMappings = new Dictionary<string, TrueBatchFileMapping>();
            var errors = new List<BatchFileError>();
            int uploadedCount = 0;
            int failedCount = 0;
            
            foreach (var file in request.Files)
            {
                try
                {
                    // Download from Drive
                    var downloadResult = await _driveService.DownloadFileAsync(file.FileId, request.AccessToken);
                    
                    if (downloadResult == null)
                    {
                        errors.Add(new BatchFileError
                        {
                            FileId = file.FileId,
                            FileName = file.FileName,
                            Error = "Failed to download from Drive"
                        });
                        failedCount++;
                        continue;
                    }
                    
                    // Upload to Gemini
                    var (mapping, error) = await _batchService.UploadFileToGeminiAsync(
                        downloadResult.Value.Content,
                        file.FileName,
                        request.GeminiApiKey);
                    
                    if (mapping != null)
                    {
                        mapping.FileId = file.FileId;
                        fileMappings[file.FileId] = mapping;
                        uploadedCount++;
                    }
                    else
                    {
                        _logger.LogWarning("Gemini upload failed for {FileName} ({FileId}): {Error}",
                            file.FileName, file.FileId, error);
                        errors.Add(new BatchFileError
                        {
                            FileId = file.FileId,
                            FileName = file.FileName,
                            Error = error ?? "Upload failed"
                        });
                        failedCount++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to process file {FileId}", file.FileId);
                    errors.Add(new BatchFileError
                    {
                        FileId = file.FileId,
                        FileName = file.FileName,
                        Error = ex.Message
                    });
                    failedCount++;
                }
            }
            
            var batchId = request.BatchId ?? $"batch_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}";
            
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, new UploadFilesToGeminiResponse
            {
                Success = true,
                BatchId = batchId,
                UploadedFiles = uploadedCount,
                FailedFiles = failedCount,
                TotalFiles = request.Files.Count,
                FileMappings = fileMappings,
                Errors = errors,
                IsComplete = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in UploadFilesToGemini function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new UploadFilesToGeminiResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    #region JSONL and Batch Submission

    [Function("CreateBatchJsonl")]
    public async Task<HttpResponseData> CreateBatchJsonl(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/jsonl")] HttpRequestData req)
    {
        _logger.LogInformation("CreateBatchJsonl function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<CreateBatchJsonlRequest>();
            
            if (request == null || request.FileMappings.Count == 0)
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new CreateBatchJsonlResponse
                {
                    Success = false,
                    Error = "Missing required fields: fileMappings is required"
                });
            }
            
            var result = _batchService.CreateBatchJsonl(request);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in CreateBatchJsonl function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new CreateBatchJsonlResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    [Function("SubmitBatchJob")]
    public async Task<HttpResponseData> SubmitBatchJob(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/submit")] HttpRequestData req)
    {
        _logger.LogInformation("SubmitBatchJob function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<SubmitBatchJobRequest>();
            
            if (request == null || 
                string.IsNullOrEmpty(request.JsonlContent) || 
                string.IsNullOrEmpty(request.GeminiApiKey) ||
                string.IsNullOrEmpty(request.GeminiModel))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new SubmitBatchJobResponse
                {
                    Success = false,
                    Error = "Missing required fields: jsonlContent, geminiApiKey, and geminiModel are required"
                });
            }
            
            var result = await _batchService.SubmitBatchJobAsync(request);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in SubmitBatchJob function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new SubmitBatchJobResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    #region Status and Results

    [Function("GetBatchStatus")]
    public async Task<HttpResponseData> GetBatchStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/status")] HttpRequestData req)
    {
        _logger.LogInformation("GetBatchStatus function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<GetBatchStatusRequest>();
            
            if (request == null || 
                string.IsNullOrEmpty(request.GeminiBatchName) || 
                string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new GetBatchStatusResponse
                {
                    Success = false,
                    Error = "Missing required fields: geminiBatchName and geminiApiKey are required"
                });
            }
            
            var result = await _batchService.GetBatchStatusAsync(request);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in GetBatchStatus function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new GetBatchStatusResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    [Function("GetBatchResults")]
    public async Task<HttpResponseData> GetBatchResults(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/results")] HttpRequestData req)
    {
        _logger.LogInformation("GetBatchResults function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<GetBatchResultsRequest>();
            
            if (request == null || 
                string.IsNullOrEmpty(request.ResponsesFile) || 
                string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new GetBatchResultsResponse
                {
                    Success = false,
                    Error = "Missing required fields: responsesFile and geminiApiKey are required"
                });
            }
            
            var result = await _batchService.GetBatchResultsAsync(request);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in GetBatchResults function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new GetBatchResultsResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    #region Cancel All Batches

    [Function("CancelAllBatches")]
    public async Task<HttpResponseData> CancelAllBatches(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/cancel-all")] HttpRequestData req)
    {
        _logger.LogInformation("CancelAllBatches function triggered");

        try
        {
            var request = await req.ReadFromJsonAsync<CancelAllBatchesRequest>();

            if (request == null || string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new CancelAllBatchesResponse
                {
                    Success = false,
                    Error = "Missing required field: geminiApiKey"
                });
            }

            var result = await _batchService.CancelAllActiveBatchesAsync(request.GeminiApiKey);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in CancelAllBatches function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new CancelAllBatchesResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    #region Delete All Files

    [Function("DeleteAllGeminiFiles")]
    public async Task<HttpResponseData> DeleteAllGeminiFiles(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/delete-all-files")] HttpRequestData req)
    {
        _logger.LogInformation("DeleteAllGeminiFiles function triggered");

        try
        {
            var request = await req.ReadFromJsonAsync<DeleteAllGeminiFilesRequest>();

            if (request == null || string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new DeleteAllGeminiFilesResponse
                {
                    Success = false,
                    Error = "Missing required field: geminiApiKey"
                });
            }

            var result = await _batchService.DeleteAllFilesAsync(request.GeminiApiKey, request.MaxFiles);
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in DeleteAllGeminiFiles function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new DeleteAllGeminiFilesResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    #region Cleanup

    [Function("CleanupBatch")]
    public async Task<HttpResponseData> CleanupBatch(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "batch/cleanup")] HttpRequestData req)
    {
        _logger.LogInformation("CleanupBatch function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<CleanupBatchRequest>();
            
            if (request == null || string.IsNullOrEmpty(request.GeminiApiKey))
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.BadRequest, new CleanupBatchResponse
                {
                    Success = false,
                    Error = "Missing required field: geminiApiKey"
                });
            }
            
            var cleanedItems = new ConcurrentQueue<string>();
            var errors = new ConcurrentQueue<string>();

            // Delete uploaded files (in parallel to stay within the managed API timeout)
            if (request.FileNames != null)
            {
                await Parallel.ForEachAsync(request.FileNames, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (fileName, _) =>
                {
                    if (await _batchService.DeleteGeminiFileAsync(fileName, request.GeminiApiKey))
                    {
                        cleanedItems.Enqueue($"file:{fileName}");
                    }
                    else
                    {
                        errors.Enqueue($"Failed to delete: {fileName}");
                    }
                });
            }
            
            // Delete JSONL file
            if (!string.IsNullOrEmpty(request.JsonlFileUri))
            {
                if (await _batchService.DeleteGeminiFileAsync(request.JsonlFileUri, request.GeminiApiKey))
                {
                    cleanedItems.Enqueue($"jsonl:{request.JsonlFileUri}");
                }
            }
            
            // Delete context cache
            if (!string.IsNullOrEmpty(request.GeminiCacheName))
            {
                var deleteResult = await _batchService.DeleteContextCacheAsync(new DeleteContextCacheRequest
                {
                    GeminiCacheName = request.GeminiCacheName,
                    GeminiApiKey = request.GeminiApiKey
                });
                
                if (deleteResult.Success)
                {
                    cleanedItems.Enqueue($"cache:{request.GeminiCacheName}");
                }
            }
            
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, new CleanupBatchResponse
            {
                Success = true,
                CleanedItems = cleanedItems.ToList(),
                Errors = errors.IsEmpty ? null : errors.ToList(),
                Message = $"Cleaned up {cleanedItems.Count} item(s)"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in CleanupBatch function");
            return await CreateJsonResponseAsync(req, HttpStatusCode.InternalServerError, new CleanupBatchResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    #endregion

    private static async Task<HttpResponseData> CreateJsonResponseAsync<T>(
        HttpRequestData req, HttpStatusCode statusCode, T body)
    {
        var response = req.CreateResponse(statusCode);
        await response.WriteAsJsonAsync(body);
        return response;
    }
}

