using System.Text.Json.Serialization;

namespace Classifications.Net.Shared.Api;

/// <summary>
/// Request to analyze a single document
/// </summary>
public class AnalyzeDocumentRequest
{
    /// <summary>
    /// Google Drive file ID
    /// </summary>
    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;
    
    /// <summary>
    /// File name for display
    /// </summary>
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;
    
    /// <summary>
    /// Google OAuth access token for Drive API
    /// </summary>
    [JsonPropertyName("accessToken")]
    public string AccessToken { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini API key
    /// </summary>
    [JsonPropertyName("geminiApiKey")]
    public string GeminiApiKey { get; set; } = string.Empty;
    
    /// <summary>
    /// Gemini model to use (e.g., "gemini-3-flash-preview")
    /// </summary>
    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    /// <summary>
    /// The analysis prompt
    /// </summary>
    [JsonPropertyName("prompt")]
    public string Prompt { get; set; } = string.Empty;
}

/// <summary>
/// Response from document analysis
/// </summary>
public class AnalyzeDocumentResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("fileId")]
    public string FileId { get; set; } = string.Empty;
    
    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;
    
    /// <summary>
    /// Raw text response from Gemini (JSON string)
    /// </summary>
    [JsonPropertyName("rawText")]
    public string? RawText { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
    
    [JsonPropertyName("processedAt")]
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}

