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
}

public class BatchAnalyzerService : IBatchAnalyzerService
{
    private readonly IJSRuntime _jsRuntime;
    private readonly JsonSerializerOptions _jsonOptions;

    public BatchAnalyzerService(IJSRuntime jsRuntime)
    {
        _jsRuntime = jsRuntime;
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

            var (analysis, parseError) = TryParseDynamicAnalysis(result.RawText);
            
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

    private (DynamicAnalysis? Analysis, string? Error) TryParseDynamicAnalysis(string rawText)
    {
        // First, try direct parsing
        var analysis = DynamicAnalysis.Parse(rawText);
        if (analysis != null && analysis.Fields.Count > 0)
            return (analysis, null);
        
        // Try to fix common Gemini JSON issues (unescaped quotes in strings)
        var fixedJson = FixUnescapedQuotesInJson(rawText);
        if (fixedJson != rawText)
        {
            analysis = DynamicAnalysis.Parse(fixedJson);
            if (analysis != null && analysis.Fields.Count > 0)
                return (analysis, null);
        }
        
        // Try to extract JSON from markdown code blocks if present
        var jsonContent = ExtractJsonFromMarkdown(rawText);
        if (jsonContent != null)
        {
            analysis = DynamicAnalysis.Parse(jsonContent);
            if (analysis != null && analysis.Fields.Count > 0)
                return (analysis, null);
        }
        
        return (null, "Failed to parse JSON from response");
    }

    private string FixUnescapedQuotesInJson(string json)
    {
        var result = new System.Text.StringBuilder();
        bool inString = false;
        bool escaped = false;
        
        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            
            if (escaped)
            {
                escaped = false;
                result.Append(c);
                continue;
            }
            
            if (c == '\\')
            {
                escaped = true;
                result.Append(c);
                continue;
            }
            
            if (c == '"')
            {
                if (!inString)
                {
                    inString = true;
                    result.Append(c);
                }
                else
                {
                    bool looksLikeStringEnd = false;
                    
                    int checkIndex = i + 1;
                    while (checkIndex < json.Length && char.IsWhiteSpace(json[checkIndex]))
                    {
                        checkIndex++;
                    }
                    
                    if (checkIndex >= json.Length)
                    {
                        looksLikeStringEnd = true;
                    }
                    else
                    {
                        char nextNonWhitespace = json[checkIndex];
                        looksLikeStringEnd = nextNonWhitespace == ':' || 
                                            nextNonWhitespace == ',' || 
                                            nextNonWhitespace == '}' || 
                                            nextNonWhitespace == ']';
                    }
                    
                    if (looksLikeStringEnd)
                    {
                        inString = false;
                        result.Append(c);
                    }
                    else
                    {
                        result.Append('\\');
                        result.Append('"');
                    }
                }
            }
            else
            {
                result.Append(c);
            }
        }
        
        return result.ToString();
    }

    private string? ExtractJsonFromMarkdown(string text)
    {
        var jsonStart = text.IndexOf("```json");
        if (jsonStart >= 0)
        {
            var contentStart = text.IndexOf('\n', jsonStart) + 1;
            var contentEnd = text.IndexOf("```", contentStart);
            if (contentEnd > contentStart)
            {
                return text.Substring(contentStart, contentEnd - contentStart).Trim();
            }
        }

        jsonStart = text.IndexOf('{');
        var jsonEnd = text.LastIndexOf('}');
        if (jsonStart >= 0 && jsonEnd > jsonStart)
        {
            return text.Substring(jsonStart, jsonEnd - jsonStart + 1);
        }

        return null;
    }
}
