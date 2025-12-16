using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Services;

/// <summary>
/// Service for interacting with Gemini API for sequential document analysis
/// </summary>
public interface IGeminiService
{
    /// <summary>
    /// Analyzes a document using Gemini generateContent API
    /// </summary>
    Task<(string? RawText, string? Error)> AnalyzeDocumentAsync(
        string base64Content, 
        string mimeType, 
        string apiKey, 
        string prompt, 
        string model);
}

public class GeminiService : IGeminiService
{
    private const string GEMINI_API_BASE = "https://generativelanguage.googleapis.com/v1beta/models";
    private const int MAX_RETRIES = 3;
    private const int RETRY_DELAY_MS = 1000;
    
    private readonly HttpClient _httpClient;
    private readonly ILogger<GeminiService> _logger;

    public GeminiService(HttpClient httpClient, ILogger<GeminiService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<(string? RawText, string? Error)> AnalyzeDocumentAsync(
        string base64Content, 
        string mimeType, 
        string apiKey, 
        string prompt, 
        string model)
    {
        var url = $"{GEMINI_API_BASE}/{model}:generateContent?key={apiKey}";
        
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
                            InlineData = new GeminiInlineData
                            {
                                MimeType = mimeType,
                                Data = base64Content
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
}

/// <summary>
/// Exception for retryable Gemini API errors
/// </summary>
public class GeminiRetryableException : Exception
{
    public GeminiRetryableException(string message) : base(message) { }
}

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

