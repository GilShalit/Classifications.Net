using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Services;

/// <summary>
/// Service for interacting with Gemini API - provides low-level primitives for file operations and content generation
/// </summary>
public interface IGeminiService
{
    /// <summary>
    /// Uploads a file to Gemini File API using resumable upload protocol.
    /// The file will be polled until it reaches ACTIVE state.
    /// </summary>
    /// <param name="fileContent">The raw file content as bytes</param>
    /// <param name="fileName">Display name for the file in Gemini</param>
    /// <param name="apiKey">Gemini API key</param>
    /// <param name="mimeType">MIME type of the file. Defaults to "application/pdf" if not specified.
    /// Common values: "application/pdf", "image/png", "image/jpeg", "text/plain"</param>
    /// <returns>Upload result with file URI and name, or error message</returns>
    Task<GeminiFileUploadResult> UploadFileAsync(
        byte[] fileContent,
        string fileName,
        string apiKey,
        string mimeType = "application/pdf");

    /// <summary>
    /// Deletes a file from Gemini File API
    /// </summary>
    /// <param name="geminiFileName">The Gemini file name (e.g., "files/abc123")</param>
    /// <param name="apiKey">Gemini API key</param>
    /// <returns>True if deleted successfully or file didn't exist</returns>
    Task<bool> DeleteFileAsync(string geminiFileName, string apiKey);

    /// <summary>
    /// Analyzes a document using Gemini generateContent API with file_data reference.
    /// This requires the file to be already uploaded to Gemini.
    /// </summary>
    /// <param name="fileUri">The Gemini file URI from upload result</param>
    /// <param name="mimeType">MIME type of the file</param>
    /// <param name="apiKey">Gemini API key</param>
    /// <param name="prompt">The analysis prompt</param>
    /// <param name="model">Gemini model to use</param>
    /// <returns>Raw text response or error message</returns>
    Task<(string? RawText, string? Error)> AnalyzeWithFileDataAsync(
        string fileUri,
        string mimeType,
        string apiKey,
        string prompt,
        string model);
}

public class GeminiService : IGeminiService
{
    private const string GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta";
    private const int MAX_RETRIES = 3;
    private const int RETRY_DELAY_MS = 1000;
    // Reduced from 30 to 12 to stay within Azure Static Web Apps managed API 45s timeout
    // (12 polls * 1s = 12s for file activation, leaving ~30s for other operations)
    private const int FILE_ACTIVE_POLL_MAX_ATTEMPTS = 12;
    private const int FILE_ACTIVE_POLL_DELAY_MS = 1000;

    private readonly HttpClient _httpClient;
    private readonly ILogger<GeminiService> _logger;

    public GeminiService(HttpClient httpClient, ILogger<GeminiService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    #region File Operations

    public async Task<GeminiFileUploadResult> UploadFileAsync(
        byte[] fileContent,
        string fileName,
        string apiKey,
        string mimeType = "application/pdf")
    {
        try
        {
            // Step 1: Initiate resumable upload
            var initUrl = $"https://generativelanguage.googleapis.com/upload/v1beta/files?key={apiKey}";

            using var initRequest = new HttpRequestMessage(HttpMethod.Post, initUrl);
            initRequest.Headers.Add("X-Goog-Upload-Protocol", "resumable");
            initRequest.Headers.Add("X-Goog-Upload-Command", "start");
            initRequest.Headers.Add("X-Goog-Upload-Header-Content-Length", fileContent.Length.ToString());
            initRequest.Headers.Add("X-Goog-Upload-Header-Content-Type", mimeType);

            var initBody = JsonSerializer.Serialize(new { file = new { displayName = fileName } });
            initRequest.Content = new StringContent(initBody, Encoding.UTF8, "application/json");

            var initResponse = await _httpClient.SendAsync(initRequest);

            if (!initResponse.IsSuccessStatusCode)
            {
                var errorText = await initResponse.Content.ReadAsStringAsync();
                return GeminiFileUploadResult.Failed($"Init failed ({initResponse.StatusCode}): {errorText}");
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
                return GeminiFileUploadResult.Failed("No upload URL in response headers");
            }

            // Step 2: Upload file content
            using var uploadRequest = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
            uploadRequest.Headers.Add("X-Goog-Upload-Command", "upload, finalize");
            uploadRequest.Headers.Add("X-Goog-Upload-Offset", "0");
            uploadRequest.Content = new ByteArrayContent(fileContent);
            uploadRequest.Content.Headers.ContentType = new MediaTypeHeaderValue(mimeType);

            var uploadResponse = await _httpClient.SendAsync(uploadRequest);

            if (!uploadResponse.IsSuccessStatusCode)
            {
                var errorText = await uploadResponse.Content.ReadAsStringAsync();
                return GeminiFileUploadResult.Failed($"Upload failed ({uploadResponse.StatusCode}): {errorText}");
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
                return GeminiFileUploadResult.Failed("No file name in upload response");
            }

            // Step 3: Wait for file to become ACTIVE
            for (int i = 0; i < FILE_ACTIVE_POLL_MAX_ATTEMPTS; i++)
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
                        _logger.LogInformation("File {FileName} uploaded successfully as {GeminiFileName}", fileName, geminiFileName);
                        return GeminiFileUploadResult.Succeeded(
                            geminiFileName,
                            geminiFileUri ?? $"https://generativelanguage.googleapis.com/v1beta/{geminiFileName}",
                            mimeType);
                    }

                    if (state == "FAILED")
                    {
                        return GeminiFileUploadResult.Failed($"File processing failed: {geminiFileName}");
                    }
                }

                await Task.Delay(FILE_ACTIVE_POLL_DELAY_MS);
            }

            // Return with warning after timeout - file might still become active
            _logger.LogWarning("File {FileName} upload polling timed out, returning anyway", fileName);
            return GeminiFileUploadResult.Succeeded(
                geminiFileName,
                geminiFileUri ?? $"https://generativelanguage.googleapis.com/v1beta/{geminiFileName}",
                mimeType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception uploading file {FileName} to Gemini", fileName);
            return GeminiFileUploadResult.Failed(ex.Message);
        }
    }

    public async Task<bool> DeleteFileAsync(string geminiFileName, string apiKey)
    {
        try
        {
            var url = $"{GEMINI_API_BASE}/{geminiFileName}?key={apiKey}";
            var response = await _httpClient.DeleteAsync(url);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _logger.LogInformation("Deleted Gemini file {FileName}", geminiFileName);
                return true;
            }

            var errorText = await response.Content.ReadAsStringAsync();
            _logger.LogWarning("Failed to delete Gemini file {FileName}: {StatusCode} - {Error}",
                geminiFileName, response.StatusCode, errorText);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Exception deleting Gemini file {FileName}", geminiFileName);
            return false;
        }
    }

    #endregion

    #region Content Generation

    public async Task<(string? RawText, string? Error)> AnalyzeWithFileDataAsync(
        string fileUri,
        string mimeType,
        string apiKey,
        string prompt,
        string model)
    {
        var url = $"{GEMINI_API_BASE}/models/{model}:generateContent?key={apiKey}";

        var requestBody = new GeminiRequest
        {
            Contents = new List<GeminiContent>
            {
                new GeminiContent
                {
                    Parts = new List<GeminiPart>
                    {
                        new GeminiPart { Text = prompt },
                        new GeminiPart
                        {
                            FileData = new GeminiFileData
                            {
                                FileUri = fileUri,
                                MimeType = mimeType
                            }
                        }
                    }
                }
            },
            GenerationConfig = new GeminiGenerationConfig
            {
                Temperature = 0.1,
                TopK = 32,
                TopP = 1,
                MaxOutputTokens = 32768,
                ResponseMimeType = "application/json"
            }
        };

        Exception? lastException = null;

        for (int attempt = 1; attempt <= MAX_RETRIES; attempt++)
        {
            try
            {
                var result = await ExecuteGeminiRequestAsync(url, requestBody);
                return result;
            }
            catch (GeminiRetryableException ex)
            {
                lastException = ex;
                if (attempt < MAX_RETRIES)
                {
                    var delay = RETRY_DELAY_MS * (int)Math.Pow(2, attempt - 1);
                    _logger.LogWarning("Attempt {Attempt} failed: {Message}. Retrying in {Delay}ms...",
                        attempt, ex.Message, delay);
                    await Task.Delay(delay);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Non-retryable error during Gemini API call");
                return (null, ex.Message);
            }
        }

        return (null, lastException?.Message ?? "Max retries exceeded");
    }

    private async Task<(string? RawText, string? Error)> ExecuteGeminiRequestAsync(string url, GeminiRequest requestBody)
    {
        var json = JsonSerializer.Serialize(requestBody, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await _httpClient.PostAsync(url, content);
        var responseText = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;

            // Check for retryable HTTP errors
            if (statusCode >= 500 || statusCode == 429)
            {
                throw new GeminiRetryableException($"Gemini API error ({statusCode}): {responseText}");
            }

            return (null, $"Gemini API error ({statusCode}): {responseText}");
        }

        using var doc = JsonDocument.Parse(responseText);
        var root = doc.RootElement;

        // Check for candidates
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
        {
            throw new GeminiRetryableException("No response candidates from Gemini");
        }

        var candidate = candidates[0];

        // Check finish reason
        if (candidate.TryGetProperty("finishReason", out var finishReasonProp))
        {
            var finishReason = finishReasonProp.GetString();

            if (finishReason == "MAX_TOKENS")
            {
                throw new GeminiRetryableException("Response truncated: output exceeded maxOutputTokens");
            }

            if (finishReason == "SAFETY")
            {
                return (null, "Response blocked by safety filters");
            }

            if (finishReason == "RECITATION")
            {
                return (null, "Response blocked due to recitation/copyright concerns");
            }
        }

        // Extract text content
        if (candidate.TryGetProperty("content", out var contentProp) &&
            contentProp.TryGetProperty("parts", out var parts) &&
            parts.GetArrayLength() > 0 &&
            parts[0].TryGetProperty("text", out var textProp))
        {
            return (textProp.GetString(), null);
        }

        throw new GeminiRetryableException("No text content in Gemini response");
    }

    #endregion
}

#region Result Types

/// <summary>
/// Result of a Gemini file upload operation
/// </summary>
public class GeminiFileUploadResult
{
    public bool Success { get; init; }
    public string? GeminiFileName { get; init; }
    public string? GeminiFileUri { get; init; }
    public string? MimeType { get; init; }
    public string? Error { get; init; }

    public static GeminiFileUploadResult Succeeded(string geminiFileName, string geminiFileUri, string mimeType) =>
        new() { Success = true, GeminiFileName = geminiFileName, GeminiFileUri = geminiFileUri, MimeType = mimeType };

    public static GeminiFileUploadResult Failed(string error) =>
        new() { Success = false, Error = error };
}

#endregion

#region Exceptions

/// <summary>
/// Exception for retryable Gemini API errors
/// </summary>
public class GeminiRetryableException : Exception
{
    public GeminiRetryableException(string message) : base(message) { }
}

#endregion

#region Gemini API Request Models

public class GeminiRequest
{
    public List<GeminiContent> Contents { get; set; } = new();
    public GeminiGenerationConfig? GenerationConfig { get; set; }
}

public class GeminiContent
{
    public string? Role { get; set; }
    public List<GeminiPart> Parts { get; set; } = new();
}

public class GeminiPart
{
    public string? Text { get; set; }

    [JsonPropertyName("inline_data")]
    public GeminiInlineData? InlineData { get; set; }

    [JsonPropertyName("file_data")]
    public GeminiFileData? FileData { get; set; }
}

public class GeminiInlineData
{
    [JsonPropertyName("mime_type")]
    public string MimeType { get; set; } = string.Empty;
    public string Data { get; set; } = string.Empty;
}

public class GeminiFileData
{
    [JsonPropertyName("file_uri")]
    public string FileUri { get; set; } = string.Empty;

    [JsonPropertyName("mime_type")]
    public string MimeType { get; set; } = string.Empty;
}

public class GeminiGenerationConfig
{
    public double Temperature { get; set; } = 0.1;
    public int TopK { get; set; } = 32;
    public double TopP { get; set; } = 1;
    public int MaxOutputTokens { get; set; } = 32768;

    [JsonPropertyName("responseMimeType")]
    public string ResponseMimeType { get; set; } = "application/json";
}

#endregion
