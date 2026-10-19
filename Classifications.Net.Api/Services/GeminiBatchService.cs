using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Classifications.Net.Shared.Api;
using Classifications.Net.Shared.Models;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Services;

/// <summary>
/// Service for Gemini Batch API operations.
/// Uses IGeminiService for low-level file operations.
/// </summary>
public interface IGeminiBatchService
{
    /// <summary>
    /// Creates a context cache for the prompt
    /// </summary>
    Task<CreateContextCacheResponse> CreateContextCacheAsync(CreateContextCacheRequest request);

    /// <summary>
    /// Deletes a context cache
    /// </summary>
    Task<DeleteContextCacheResponse> DeleteContextCacheAsync(DeleteContextCacheRequest request);

    /// <summary>
    /// Uploads a file to Gemini File API (delegates to IGeminiService)
    /// </summary>
    Task<(TrueBatchFileMapping? Mapping, string? Error)> UploadFileToGeminiAsync(
        byte[] fileContent,
        string fileName,
        string apiKey);

    /// <summary>
    /// Creates JSONL content for batch processing
    /// </summary>
    CreateBatchJsonlResponse CreateBatchJsonl(CreateBatchJsonlRequest request);

    /// <summary>
    /// Submits a batch job to Gemini
    /// </summary>
    Task<SubmitBatchJobResponse> SubmitBatchJobAsync(SubmitBatchJobRequest request);

    /// <summary>
    /// Gets batch job status
    /// </summary>
    Task<GetBatchStatusResponse> GetBatchStatusAsync(GetBatchStatusRequest request);

    /// <summary>
    /// Gets batch results from output file
    /// </summary>
    Task<GetBatchResultsResponse> GetBatchResultsAsync(GetBatchResultsRequest request);

    /// <summary>
    /// Deletes a file from Gemini File API (delegates to IGeminiService)
    /// </summary>
    Task<bool> DeleteGeminiFileAsync(string fileName, string apiKey);

    /// <summary>
    /// Lists all Gemini batch jobs and cancels any that are still active.
    /// Best-effort: errors are logged but do not throw.
    /// </summary>
    Task<CancelAllBatchesResponse> CancelAllActiveBatchesAsync(string apiKey);

    /// <summary>
    /// Lists one page of files in the Gemini File API and deletes them.
    /// Call repeatedly while the response's HasMore is true.
    /// </summary>
    Task<DeleteAllGeminiFilesResponse> DeleteAllFilesAsync(string apiKey, int maxFiles);
}

public class GeminiBatchService : IGeminiBatchService
{
    private const string GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";

    private readonly HttpClient _httpClient;
    private readonly IGeminiService _geminiService;
    private readonly ILogger<GeminiBatchService> _logger;

    public GeminiBatchService(
        HttpClient httpClient,
        IGeminiService geminiService,
        ILogger<GeminiBatchService> logger)
    {
        _httpClient = httpClient;
        _geminiService = geminiService;
        _logger = logger;
    }

    public async Task<CreateContextCacheResponse> CreateContextCacheAsync(CreateContextCacheRequest request)
    {
        try
        {
            var url = $"{GEMINI_API_BASE}/cachedContents?key={request.GeminiApiKey}";
            var fullModelName = $"models/{request.GeminiModel}";

            var requestBody = new
            {
                model = fullModelName,
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = request.Prompt } }
                    }
                },
                ttl = $"{request.TtlSeconds}s",
                displayName = $"batch_cache_{DateTime.UtcNow:yyyyMMddHHmmss}"
            };

            var json = JsonSerializer.Serialize(requestBody);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _httpClient.PostAsync(url, content);
            var responseText = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Cache creation failed ({StatusCode}): {Response}", response.StatusCode, responseText);
                return new CreateContextCacheResponse
                {
                    Success = false,
                    Error = $"Cache creation failed: {responseText}"
                };
            }

            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;

            var cacheName = root.GetProperty("name").GetString();
            var expiresAt = root.TryGetProperty("expireTime", out var expProp)
                ? DateTime.Parse(expProp.GetString()!)
                : (DateTime?)null;

            return new CreateContextCacheResponse
            {
                Success = true,
                GeminiCacheName = cacheName,
                ExpiresAt = expiresAt
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception creating context cache");
            return new CreateContextCacheResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<DeleteContextCacheResponse> DeleteContextCacheAsync(DeleteContextCacheRequest request)
    {
        try
        {
            var url = $"{GEMINI_API_BASE}/{request.GeminiCacheName}?key={request.GeminiApiKey}";
            var response = await _httpClient.DeleteAsync(url);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new DeleteContextCacheResponse
                {
                    Success = true,
                    AlreadyDeleted = response.StatusCode == System.Net.HttpStatusCode.NotFound
                };
            }

            var responseText = await response.Content.ReadAsStringAsync();
            return new DeleteContextCacheResponse
            {
                Success = false,
                Error = $"Delete failed ({response.StatusCode}): {responseText}"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception deleting context cache");
            return new DeleteContextCacheResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    /// <summary>
    /// Uploads a file to Gemini File API.
    /// Delegates to IGeminiService.UploadFileAsync and maps the result.
    /// </summary>
    public async Task<(TrueBatchFileMapping? Mapping, string? Error)> UploadFileToGeminiAsync(
        byte[] fileContent,
        string fileName,
        string apiKey)
    {
        var result = await _geminiService.UploadFileAsync(fileContent, fileName, apiKey);

        if (!result.Success)
        {
            return (null, result.Error);
        }

        return (new TrueBatchFileMapping
        {
            FileName = fileName,
            GeminiFileName = result.GeminiFileName,
            GeminiFileUri = result.GeminiFileUri
        }, null);
    }

    public CreateBatchJsonlResponse CreateBatchJsonl(CreateBatchJsonlRequest request)
    {
        try
        {
            var jsonlLines = new List<string>();
            var lineMapping = new List<LineMappingEntry>();

            foreach (var kvp in request.FileMappings)
            {
                var mapping = kvp.Value;

                if (string.IsNullOrEmpty(mapping.GeminiFileUri))
                    continue;

                // Use FileId as the correlation key for reliable input→output mapping
                var lineKey = mapping.FileId;

                lineMapping.Add(new LineMappingEntry
                {
                    LineIndex = jsonlLines.Count,
                    Key = lineKey,
                    FileId = mapping.FileId,
                    FileName = mapping.FileName,
                    GeminiFileUri = mapping.GeminiFileUri
                });

                var parts = new List<object>();

                // Add prompt as first part if no cached content
                if (string.IsNullOrEmpty(request.GeminiCacheName) && !string.IsNullOrEmpty(request.Prompt))
                {
                    parts.Add(new { text = request.Prompt });
                }

                // Add file data
                parts.Add(new
                {
                    fileData = new
                    {
                        fileUri = mapping.GeminiFileUri,
                        mimeType = "application/pdf"
                    }
                });

                var jsonlLine = new Dictionary<string, object>
                {
                    // key field enables reliable correlation of output lines to input requests
                    ["key"] = lineKey,
                    ["request"] = new Dictionary<string, object>
                    {
                        ["contents"] = new[]
                        {
                            new
                            {
                                role = "user",
                                parts = parts
                            }
                        },
                        ["generationConfig"] = new
                        {
                            responseMimeType = "application/json"
                        }
                    }
                };

                // Add cached content if available
                if (!string.IsNullOrEmpty(request.GeminiCacheName))
                {
                    ((Dictionary<string, object>)jsonlLine["request"])["cachedContent"] = request.GeminiCacheName;
                }

                jsonlLines.Add(JsonSerializer.Serialize(jsonlLine));
            }

            return new CreateBatchJsonlResponse
            {
                Success = true,
                BatchId = request.BatchId,
                JsonlLineCount = jsonlLines.Count,
                JsonlContent = string.Join("\n", jsonlLines),
                LineMapping = lineMapping
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception creating JSONL");
            return new CreateBatchJsonlResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<SubmitBatchJobResponse> SubmitBatchJobAsync(SubmitBatchJobRequest request)
    {
        try
        {
            // Step 1: Upload JSONL file
            var jsonlBytes = Encoding.UTF8.GetBytes(request.JsonlContent);
            var jsonlFileName = $"batch-{request.BatchId}.jsonl";

            // Initiate upload
            var initUrl = $"https://generativelanguage.googleapis.com/upload/v1beta/files?key={request.GeminiApiKey}";

            using var initRequest = new HttpRequestMessage(HttpMethod.Post, initUrl);
            initRequest.Headers.Add("X-Goog-Upload-Protocol", "resumable");
            initRequest.Headers.Add("X-Goog-Upload-Command", "start");
            initRequest.Headers.Add("X-Goog-Upload-Header-Content-Length", jsonlBytes.Length.ToString());
            initRequest.Headers.Add("X-Goog-Upload-Header-Content-Type", "application/jsonl");

            var initBody = JsonSerializer.Serialize(new { file = new { displayName = jsonlFileName } });
            initRequest.Content = new StringContent(initBody, Encoding.UTF8, "application/json");

            var initResponse = await _httpClient.SendAsync(initRequest);

            if (!initResponse.IsSuccessStatusCode)
            {
                var errorText = await initResponse.Content.ReadAsStringAsync();
                return new SubmitBatchJobResponse
                {
                    Success = false,
                    Error = $"Failed to initiate JSONL upload: {errorText}"
                };
            }

            string? uploadUrl = null;
            if (initResponse.Headers.TryGetValues("X-Goog-Upload-URL", out var urls))
            {
                uploadUrl = urls.FirstOrDefault();
            }
            else if (initResponse.Headers.TryGetValues("x-goog-upload-url", out var urlsLower))
            {
                uploadUrl = urlsLower.FirstOrDefault();
            }

            if (string.IsNullOrEmpty(uploadUrl))
            {
                return new SubmitBatchJobResponse
                {
                    Success = false,
                    Error = "No upload URL for JSONL file"
                };
            }

            // Upload JSONL content
            using var uploadRequest = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
            uploadRequest.Headers.Add("X-Goog-Upload-Command", "upload, finalize");
            uploadRequest.Headers.Add("X-Goog-Upload-Offset", "0");
            uploadRequest.Content = new ByteArrayContent(jsonlBytes);
            uploadRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/jsonl");

            var uploadResponse = await _httpClient.SendAsync(uploadRequest);

            if (!uploadResponse.IsSuccessStatusCode)
            {
                var errorText = await uploadResponse.Content.ReadAsStringAsync();
                return new SubmitBatchJobResponse
                {
                    Success = false,
                    Error = $"Failed to upload JSONL: {errorText}"
                };
            }

            var uploadResponseText = await uploadResponse.Content.ReadAsStringAsync();
            using var uploadDoc = JsonDocument.Parse(uploadResponseText);
            var jsonlFileUri = uploadDoc.RootElement.GetProperty("file").GetProperty("name").GetString();

            // Wait for JSONL file to be ACTIVE
            for (int i = 0; i < 30; i++)
            {
                var statusUrl = $"{GEMINI_API_BASE}/{jsonlFileUri}?key={request.GeminiApiKey}";
                var statusResponse = await _httpClient.GetAsync(statusUrl);

                if (statusResponse.IsSuccessStatusCode)
                {
                    var statusText = await statusResponse.Content.ReadAsStringAsync();
                    using var statusDoc = JsonDocument.Parse(statusText);
                    var state = statusDoc.RootElement.GetProperty("state").GetString();

                    if (state == "ACTIVE")
                        break;
                }

                await Task.Delay(1000);
            }

            // Step 2: Create batch job
            var modelPath = $"models/{request.GeminiModel}";
            var batchUrl = $"{GEMINI_API_BASE}/{modelPath}:batchGenerateContent?key={request.GeminiApiKey}";

            // REST API requires snake_case field names
            var batchRequest = new Dictionary<string, object>
            {
                ["batch"] = new Dictionary<string, object>
                {
                    ["display_name"] = $"batch-{request.BatchId}",
                    ["input_config"] = new Dictionary<string, object>
                    {
                        ["file_name"] = jsonlFileUri!
                    }
                }
            };

            var batchJson = JsonSerializer.Serialize(batchRequest);
            using var batchContent = new StringContent(batchJson, Encoding.UTF8, "application/json");

            var batchResponse = await _httpClient.PostAsync(batchUrl, batchContent);
            var batchResponseText = await batchResponse.Content.ReadAsStringAsync();

            if (!batchResponse.IsSuccessStatusCode)
            {
                return new SubmitBatchJobResponse
                {
                    Success = false,
                    Error = $"Batch API error ({batchResponse.StatusCode}): {batchResponseText}"
                };
            }

            using var batchDoc = JsonDocument.Parse(batchResponseText);
            var geminiBatchName = batchDoc.RootElement.GetProperty("name").GetString();

            return new SubmitBatchJobResponse
            {
                Success = true,
                BatchId = request.BatchId,
                GeminiBatchName = geminiBatchName,
                JsonlFileUri = jsonlFileUri,
                SubmittedAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception submitting batch job");
            return new SubmitBatchJobResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<GetBatchStatusResponse> GetBatchStatusAsync(GetBatchStatusRequest request)
    {
        try
        {
            var url = $"{GEMINI_API_BASE}/{request.GeminiBatchName}?key={request.GeminiApiKey}";
            var response = await _httpClient.GetAsync(url);
            var responseText = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                return new GetBatchStatusResponse
                {
                    Success = false,
                    Error = $"HTTP {response.StatusCode}: {responseText}"
                };
            }

            _logger.LogDebug("Batch status response: {Response}", responseText);

            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;

            // Gemini Batch API returns an LRO: done is a top-level boolean, state is inside metadata
            var done = root.TryGetProperty("done", out var doneProp) && doneProp.GetBoolean();

            var state = root.TryGetProperty("metadata", out var metadata) &&
                        metadata.TryGetProperty("state", out var stateProp)
                        ? stateProp.GetString()
                        : null;

            // Belt-and-suspenders: also treat known terminal state strings as done
            if (!done)
                done = state is "JOB_STATE_SUCCEEDED" or "JOB_STATE_FAILED"
                    or "JOB_STATE_CANCELLED" or "JOB_STATE_EXPIRED";

            GeminiBatchStats? stats = null;
            if (metadata.ValueKind != JsonValueKind.Undefined &&
                metadata.TryGetProperty("batchStats", out var batchStatsProp))
            {
                stats = JsonSerializer.Deserialize<GeminiBatchStats>(batchStatsProp.GetRawText());
            }

            // Output file: check response.responsesFile, then dest.fileName
            string? responsesFile = null;
            if (root.TryGetProperty("response", out var responseProp) &&
                responseProp.TryGetProperty("responsesFile", out var respFileProp))
            {
                responsesFile = respFileProp.GetString();
            }
            if (responsesFile == null &&
                root.TryGetProperty("dest", out var destProp) &&
                destProp.TryGetProperty("fileName", out var destFileNameProp))
            {
                responsesFile = destFileNameProp.GetString();
            }

            return new GetBatchStatusResponse
            {
                Success = true,
                GeminiBatchName = request.GeminiBatchName,
                State = state,
                Done = done,
                BatchStats = stats,
                ResponsesFile = responsesFile
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception getting batch status");
            return new GetBatchStatusResponse
            {
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<GetBatchResultsResponse> GetBatchResultsAsync(GetBatchResultsRequest request)
    {
        try
        {
            var url = $"{GEMINI_API_BASE}/{request.ResponsesFile}:download?alt=media";

            using var httpRequest = new HttpRequestMessage(HttpMethod.Get, url);
            httpRequest.Headers.Add("x-goog-api-key", request.GeminiApiKey);

            var response = await _httpClient.SendAsync(httpRequest);
            var content = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                return new GetBatchResultsResponse
                {
                    Success = false,
                    BatchId = request.BatchId,
                    Error = $"Failed to download results: {response.StatusCode} - {content}"
                };
            }

            var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var results = new List<BatchFileResult>();
            var errors = new List<BatchFileError>();

            // Build key→mapping dictionary for reliable correlation; fall back to line index
            var keyMapping = request.LineMapping?
                .Where(m => m.Key != null)
                .ToDictionary(m => m.Key!, m => m);

            for (int i = 0; i < lines.Length; i++)
            {
                LineMappingEntry? mapping = null;
                string? lineKey = null;
                string fileId;
                string fileName;

                try
                {
                    using var lineDoc = JsonDocument.Parse(lines[i]);
                    var lineRoot = lineDoc.RootElement;

                    // Extract key for reliable correlation with input lines
                    if (lineRoot.TryGetProperty("key", out var keyProp))
                        lineKey = keyProp.GetString();

                    if (lineKey != null && keyMapping != null)
                        keyMapping.TryGetValue(lineKey, out mapping);

                    if (mapping == null && request.LineMapping != null && i < request.LineMapping.Count)
                        mapping = request.LineMapping[i];

                    fileId = mapping?.FileId ?? lineKey ?? $"line-{i}";
                    fileName = mapping?.FileName ?? "unknown";

                    // Check for error: Gemini uses "error" or "status" (with non-zero code) to report failures
                    string? errorMessage = null;
                    if (lineRoot.TryGetProperty("error", out var errorProp))
                    {
                        errorMessage = errorProp.TryGetProperty("message", out var msgProp)
                            ? msgProp.GetString()
                            : errorProp.GetRawText();
                    }
                    else if (lineRoot.TryGetProperty("status", out var statusProp) &&
                             statusProp.TryGetProperty("code", out var codeProp) &&
                             codeProp.GetInt32() != 0)
                    {
                        errorMessage = statusProp.TryGetProperty("message", out var statusMsgProp)
                            ? statusMsgProp.GetString()
                            : statusProp.GetRawText();
                    }

                    if (errorMessage != null)
                    {
                        errors.Add(new BatchFileError
                        {
                            FileId = fileId,
                            FileName = fileName,
                            Error = errorMessage
                        });
                        continue;
                    }

                    var rawText = ExtractTextFromBatchResponse(lineRoot);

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
                    _logger.LogWarning(ex, "JSON parse error for line {Index}", i);
                    errors.Add(new BatchFileError
                    {
                        FileId = $"line-{i}",
                        FileName = "unknown",
                        Error = $"JSON parse error: {ex.Message}"
                    });
                }
            }

            return new GetBatchResultsResponse
            {
                Success = true,
                BatchId = request.BatchId,
                Results = results,
                Errors = errors,
                State = "SUCCEEDED"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception getting batch results");
            return new GetBatchResultsResponse
            {
                Success = false,
                BatchId = request.BatchId,
                Error = ex.Message
            };
        }
    }

    /// <summary>
    /// Deletes a file from Gemini File API.
    /// Delegates to IGeminiService.DeleteFileAsync.
    /// </summary>
    public async Task<bool> DeleteGeminiFileAsync(string fileName, string apiKey)
    {
        return await _geminiService.DeleteFileAsync(fileName, apiKey);
    }

    /// <summary>
    /// Lists all Gemini batch jobs and cancels any that are not in a terminal state.
    /// Best-effort: individual cancel failures are logged but do not propagate.
    /// </summary>
    public async Task<CancelAllBatchesResponse> CancelAllActiveBatchesAsync(string apiKey)
    {
        var terminalStates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "JOB_STATE_SUCCEEDED", "JOB_STATE_FAILED", "JOB_STATE_CANCELLED", "JOB_STATE_EXPIRED"
        };

        try
        {
            // List all batch jobs
            var listUrl = $"{GEMINI_API_BASE}/batches?key={apiKey}";
            var listResponse = await _httpClient.GetAsync(listUrl);
            var listText = await listResponse.Content.ReadAsStringAsync();

            if (!listResponse.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to list batches ({StatusCode}): {Response}", listResponse.StatusCode, listText);
                return new CancelAllBatchesResponse { Success = false, Error = $"List failed: {listText}" };
            }

            using var listDoc = JsonDocument.Parse(listText);
            var root = listDoc.RootElement;

            // Response: { "batches": [ { "name": "batches/xxx", "done": bool, "metadata": { "state": "..." } }, ... ] }
            if (!root.TryGetProperty("batches", out var batchesArray) ||
                batchesArray.ValueKind != JsonValueKind.Array)
            {
                _logger.LogInformation("No batches found to cancel");
                return new CancelAllBatchesResponse { Success = true, CancelledCount = 0 };
            }

            int cancelledCount = 0;

            foreach (var batch in batchesArray.EnumerateArray())
            {
                var batchName = batch.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                if (string.IsNullOrEmpty(batchName)) continue;

                // Check if already in a terminal state
                var isDone = batch.TryGetProperty("done", out var doneProp) && doneProp.GetBoolean();
                var state = batch.TryGetProperty("metadata", out var meta) &&
                            meta.TryGetProperty("state", out var stateProp)
                            ? stateProp.GetString()
                            : null;

                if (isDone || (state != null && terminalStates.Contains(state)))
                {
                    _logger.LogDebug("Skipping terminal batch {Name} (state={State})", batchName, state);
                    continue;
                }

                // Cancel this batch
                try
                {
                    var cancelUrl = $"{GEMINI_API_BASE}/{batchName}:cancel?key={apiKey}";
                    var cancelResponse = await _httpClient.PostAsync(cancelUrl, null);
                    if (cancelResponse.IsSuccessStatusCode)
                    {
                        cancelledCount++;
                        _logger.LogInformation("Cancelled batch {Name}", batchName);
                    }
                    else
                    {
                        var cancelError = await cancelResponse.Content.ReadAsStringAsync();
                        _logger.LogWarning("Failed to cancel batch {Name} ({StatusCode}): {Error}",
                            batchName, cancelResponse.StatusCode, cancelError);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Exception cancelling batch {Name}", batchName);
                }
            }

            return new CancelAllBatchesResponse { Success = true, CancelledCount = cancelledCount };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception in CancelAllActiveBatchesAsync");
            return new CancelAllBatchesResponse { Success = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// Lists one page of Gemini files and deletes them in parallel.
    /// Kept to one page per call to stay within the Static Web Apps managed API timeout.
    /// </summary>
    public async Task<DeleteAllGeminiFilesResponse> DeleteAllFilesAsync(string apiKey, int maxFiles)
    {
        try
        {
            var pageSize = Math.Clamp(maxFiles, 1, 100);
            var listUrl = $"{GEMINI_API_BASE}/files?pageSize={pageSize}&key={apiKey}";
            var listResponse = await _httpClient.GetAsync(listUrl);
            var listText = await listResponse.Content.ReadAsStringAsync();

            if (!listResponse.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to list files ({StatusCode}): {Response}", listResponse.StatusCode, listText);
                return new DeleteAllGeminiFilesResponse { Success = false, Error = $"List failed ({listResponse.StatusCode}): {listText}" };
            }

            using var listDoc = JsonDocument.Parse(listText);
            var root = listDoc.RootElement;

            // Response: { "files": [ { "name": "files/xxx", "sizeBytes": "123", ... } ], "nextPageToken": "..." }
            var files = new List<(string Name, long SizeBytes)>();
            if (root.TryGetProperty("files", out var filesArray) && filesArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var file in filesArray.EnumerateArray())
                {
                    var name = file.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    if (string.IsNullOrEmpty(name)) continue;

                    long size = 0;
                    if (file.TryGetProperty("sizeBytes", out var sizeProp))
                    {
                        var sizeText = sizeProp.ValueKind == JsonValueKind.String ? sizeProp.GetString() : sizeProp.GetRawText();
                        long.TryParse(sizeText, out size);
                    }
                    files.Add((name, size));
                }
            }

            var hasMore = root.TryGetProperty("nextPageToken", out var tokenProp) &&
                          !string.IsNullOrEmpty(tokenProp.GetString());

            int deletedCount = 0;
            int failedCount = 0;
            long deletedBytes = 0;

            await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (file, _) =>
            {
                if (await _geminiService.DeleteFileAsync(file.Name, apiKey))
                {
                    Interlocked.Increment(ref deletedCount);
                    Interlocked.Add(ref deletedBytes, file.SizeBytes);
                }
                else
                {
                    Interlocked.Increment(ref failedCount);
                }
            });

            _logger.LogInformation("Deleted {Deleted} Gemini file(s) ({Bytes} bytes), {Failed} failed, hasMore={HasMore}",
                deletedCount, deletedBytes, failedCount, hasMore);

            return new DeleteAllGeminiFilesResponse
            {
                Success = true,
                DeletedCount = deletedCount,
                FailedCount = failedCount,
                DeletedBytes = deletedBytes,
                HasMore = hasMore
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception in DeleteAllFilesAsync");
            return new DeleteAllGeminiFilesResponse { Success = false, Error = ex.Message };
        }
    }

    private static string? ExtractTextFromBatchResponse(JsonElement root)
    {
        try
        {
            // Primary path: confirmed output JSONL structure from Gemini Batch API
            // { "key": "...", "response": { "candidates": [{ "content": { "parts": [{ "text": "..." }] } }] } }
            if (root.TryGetProperty("response", out var responseProp) &&
                responseProp.TryGetProperty("candidates", out var responseCandidates) &&
                responseCandidates.GetArrayLength() > 0)
            {
                var candidate = responseCandidates[0];
                if (candidate.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts) &&
                    parts.GetArrayLength() > 0 &&
                    parts[0].TryGetProperty("text", out var textProp))
                {
                    return textProp.GetString();
                }
            }

            // Fallback: top-level candidates (older format or inline response)
            if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (candidate.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts) &&
                    parts.GetArrayLength() > 0 &&
                    parts[0].TryGetProperty("text", out var textProp))
                {
                    return textProp.GetString();
                }
            }

            // Further fallbacks for any unexpected shapes
            if (root.TryGetProperty("text", out var directText))
                return directText.GetString();

            if (root.TryGetProperty("content", out var directContent))
                return directContent.ValueKind == JsonValueKind.String
                    ? directContent.GetString()
                    : directContent.GetRawText();
        }
        catch
        {
            // Ignore extraction errors
        }

        return null;
    }
}
