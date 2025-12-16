using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Classifications.Net.Shared.Api;
using Classifications.Net.Shared.Models;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Services;

/// <summary>
/// Service for Gemini Batch API operations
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
    /// Uploads a file to Gemini File API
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
    /// Deletes a file from Gemini File API
    /// </summary>
    Task<bool> DeleteGeminiFileAsync(string fileName, string apiKey);
}

public class GeminiBatchService : IGeminiBatchService
{
    private const string GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";
    
    private readonly HttpClient _httpClient;
    private readonly ILogger<GeminiBatchService> _logger;

    public GeminiBatchService(HttpClient httpClient, ILogger<GeminiBatchService> logger)
    {
        _httpClient = httpClient;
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

    public async Task<(TrueBatchFileMapping? Mapping, string? Error)> UploadFileToGeminiAsync(
        byte[] fileContent, 
        string fileName, 
        string apiKey)
    {
        try
        {
            // Step 1: Initiate resumable upload
            var initUrl = $"https://generativelanguage.googleapis.com/upload/v1beta/files?key={apiKey}";
            
            using var initRequest = new HttpRequestMessage(HttpMethod.Post, initUrl);
            initRequest.Headers.Add("X-Goog-Upload-Protocol", "resumable");
            initRequest.Headers.Add("X-Goog-Upload-Command", "start");
            initRequest.Headers.Add("X-Goog-Upload-Header-Content-Length", fileContent.Length.ToString());
            initRequest.Headers.Add("X-Goog-Upload-Header-Content-Type", "application/pdf");
            
            var initBody = JsonSerializer.Serialize(new { file = new { displayName = fileName } });
            initRequest.Content = new StringContent(initBody, Encoding.UTF8, "application/json");
            
            var initResponse = await _httpClient.SendAsync(initRequest);
            
            if (!initResponse.IsSuccessStatusCode)
            {
                var errorText = await initResponse.Content.ReadAsStringAsync();
                return (null, $"Init failed ({initResponse.StatusCode}): {errorText}");
            }
            
            // Get upload URL from headers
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
                return (null, "No upload URL in response headers");
            }
            
            // Step 2: Upload file content
            using var uploadRequest = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
            uploadRequest.Headers.Add("X-Goog-Upload-Command", "upload, finalize");
            uploadRequest.Headers.Add("X-Goog-Upload-Offset", "0");
            uploadRequest.Content = new ByteArrayContent(fileContent);
            uploadRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            
            var uploadResponse = await _httpClient.SendAsync(uploadRequest);
            
            if (!uploadResponse.IsSuccessStatusCode)
            {
                var errorText = await uploadResponse.Content.ReadAsStringAsync();
                return (null, $"Upload failed ({uploadResponse.StatusCode}): {errorText}");
            }
            
            var uploadResponseText = await uploadResponse.Content.ReadAsStringAsync();
            using var uploadDoc = JsonDocument.Parse(uploadResponseText);
            var fileData = uploadDoc.RootElement.GetProperty("file");
            
            var geminiFileName = fileData.GetProperty("name").GetString();
            var geminiFileUri = fileData.TryGetProperty("uri", out var uriProp) 
                ? uriProp.GetString() 
                : $"https://generativelanguage.googleapis.com/v1beta/{geminiFileName}";
            
            if (string.IsNullOrEmpty(geminiFileName))
            {
                return (null, "No file name in upload response");
            }
            
            // Step 3: Wait for file to become ACTIVE
            for (int i = 0; i < 30; i++)
            {
                var statusUrl = $"{GEMINI_API_BASE}/{geminiFileName}?key={apiKey}";
                var statusResponse = await _httpClient.GetAsync(statusUrl);
                
                if (statusResponse.IsSuccessStatusCode)
                {
                    var statusText = await statusResponse.Content.ReadAsStringAsync();
                    using var statusDoc = JsonDocument.Parse(statusText);
                    var state = statusDoc.RootElement.GetProperty("state").GetString();
                    
                    if (statusDoc.RootElement.TryGetProperty("uri", out var statusUriProp))
                    {
                        geminiFileUri = statusUriProp.GetString();
                    }
                    
                    if (state == "ACTIVE")
                    {
                        return (new TrueBatchFileMapping
                        {
                            FileName = fileName,
                            GeminiFileName = geminiFileName,
                            GeminiFileUri = geminiFileUri ?? $"https://generativelanguage.googleapis.com/v1beta/{geminiFileName}"
                        }, null);
                    }
                    
                    if (state == "FAILED")
                    {
                        return (null, $"File processing failed: {geminiFileName}");
                    }
                }
                
                await Task.Delay(1000);
            }
            
            // Return anyway after timeout
            return (new TrueBatchFileMapping
            {
                FileName = fileName,
                GeminiFileName = geminiFileName,
                GeminiFileUri = geminiFileUri ?? $"https://generativelanguage.googleapis.com/v1beta/{geminiFileName}"
            }, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception uploading file to Gemini");
            return (null, ex.Message);
        }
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
                
                lineMapping.Add(new LineMappingEntry
                {
                    LineIndex = jsonlLines.Count,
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
            
            var batchRequest = new
            {
                batch = new
                {
                    displayName = $"batch-{request.BatchId}",
                    inputConfig = new
                    {
                        fileName = jsonlFileUri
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
            
            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;
            
            var done = root.TryGetProperty("done", out var doneProp) && doneProp.GetBoolean();
            var state = root.TryGetProperty("metadata", out var metadata) && 
                        metadata.TryGetProperty("state", out var stateProp) 
                        ? stateProp.GetString() 
                        : null;
            
            GeminiBatchStats? stats = null;
            if (metadata.ValueKind != JsonValueKind.Undefined && 
                metadata.TryGetProperty("batchStats", out var batchStatsProp))
            {
                stats = JsonSerializer.Deserialize<GeminiBatchStats>(batchStatsProp.GetRawText());
            }
            
            string? responsesFile = null;
            if (root.TryGetProperty("response", out var responseProp))
            {
                if (responseProp.TryGetProperty("responsesFile", out var respFileProp))
                {
                    responsesFile = respFileProp.GetString();
                }
            }
            if (responsesFile == null && metadata.ValueKind != JsonValueKind.Undefined &&
                metadata.TryGetProperty("output", out var outputProp) &&
                outputProp.TryGetProperty("responsesFile", out var metaRespFileProp))
            {
                responsesFile = metaRespFileProp.GetString();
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
            
            for (int i = 0; i < lines.Length; i++)
            {
                var mapping = request.LineMapping != null && i < request.LineMapping.Count 
                    ? request.LineMapping[i] 
                    : null;
                var fileId = mapping?.FileId ?? $"line-{i}";
                var fileName = mapping?.FileName ?? "unknown";
                
                try
                {
                    using var lineDoc = JsonDocument.Parse(lines[i]);
                    var lineRoot = lineDoc.RootElement;
                    
                    if (lineRoot.TryGetProperty("error", out var errorProp))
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
                        FileId = fileId,
                        FileName = fileName,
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

    public async Task<bool> DeleteGeminiFileAsync(string fileName, string apiKey)
    {
        try
        {
            var url = $"{GEMINI_API_BASE}/{fileName}?key={apiKey}";
            var response = await _httpClient.DeleteAsync(url);
            return response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotFound;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete Gemini file {FileName}", fileName);
            return false;
        }
    }

    private static string? ExtractTextFromBatchResponse(JsonElement root)
    {
        try
        {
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
        catch
        {
            // Ignore extraction errors
        }
        
        return null;
    }
}

