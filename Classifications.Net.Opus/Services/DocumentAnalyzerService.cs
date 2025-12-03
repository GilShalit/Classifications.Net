using System.Text.Json;
using Microsoft.JSInterop;
using Classifications.Net.Opus.Models;

namespace Classifications.Net.Opus.Services;

/// <summary>
/// Service for analyzing documents via Google Apps Script + Gemini
/// </summary>
public interface IDocumentAnalyzerService
{
    Task<(DocumentResult? Result, DocumentError? Error)> AnalyzeDocumentAsync(
        DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string scriptUrl,
        string prompt);
}

public class DocumentAnalyzerService : IDocumentAnalyzerService
{
    private readonly IJSRuntime _jsRuntime;
    private readonly JsonSerializerOptions _jsonOptions;

    public DocumentAnalyzerService(IJSRuntime jsRuntime)
    {
        _jsRuntime = jsRuntime;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    public async Task<(DocumentResult? Result, DocumentError? Error)> AnalyzeDocumentAsync(
        DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string scriptUrl,
        string prompt)
    {
        try
        {
            // Prepare request payload for Google Apps Script
            var payload = new
            {
                fileId = file.Id,
                accessToken = accessToken,
                geminiApiKey = geminiApiKey,
                prompt = prompt
            };

            // Call Apps Script via JavaScript (handles CORS/redirects properly)
            var response = await _jsRuntime.InvokeAsync<JsonElement>("callAppsScript", scriptUrl, payload);
            
            // Parse the response - deserialize directly from JsonElement to avoid encoding issues
            var analyzerResponse = JsonSerializer.Deserialize<AnalyzerResponse>(response, _jsonOptions);

            if (analyzerResponse == null)
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = "Failed to parse analyzer response"
                });
            }

            if (!analyzerResponse.Success)
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = analyzerResponse.Error ?? "Unknown error from analyzer"
                });
            }

            // Parse the raw text from Gemini as JSON
            if (string.IsNullOrEmpty(analyzerResponse.RawText))
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = "No analysis text returned from Gemini"
                });
            }

            // Try to parse the Gemini response
            var (analysis, parseError) = TryParseAnalysis(analyzerResponse.RawText);
            
            if (analysis != null)
            {
                return (new DocumentResult
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Analysis = analysis,
                    RawJson = analyzerResponse.RawText,
                    ProcessedAt = DateTime.UtcNow
                }, null);
            }
            else
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = $"Failed to parse Gemini response: {parseError}",
                    RawResponse = analyzerResponse.RawText
                });
            }
        }
        catch (TaskCanceledException)
        {
            return (null, new DocumentError
            {
                FileId = file.Id,
                FileName = file.Name,
                Error = "Request timed out"
            });
        }
        catch (Exception ex)
        {
            return (null, new DocumentError
            {
                FileId = file.Id,
                FileName = file.Name,
                Error = $"Exception: {ex.Message}"
            });
        }
    }

    private (DocumentAnalysis? Analysis, string? Error) TryParseAnalysis(string rawText)
    {
        try
        {
            // First, try direct parsing
            var analysis = JsonSerializer.Deserialize<DocumentAnalysis>(rawText, _jsonOptions);
            return (analysis, null);
        }
        catch (JsonException ex)
        {
            // Try to fix common Gemini JSON issues (unescaped quotes in strings)
            var fixedJson = FixUnescapedQuotesInJson(rawText);
            if (fixedJson != rawText)
            {
                try
                {
                    var analysis = JsonSerializer.Deserialize<DocumentAnalysis>(fixedJson, _jsonOptions);
                    return (analysis, null);
                }
                catch (JsonException)
                {
                    // Continue to other fallbacks
                }
            }
            
            // Try to extract JSON from markdown code blocks if present
            var jsonContent = ExtractJsonFromMarkdown(rawText);
            if (jsonContent != null)
            {
                try
                {
                    var analysis = JsonSerializer.Deserialize<DocumentAnalysis>(jsonContent, _jsonOptions);
                    return (analysis, null);
                }
                catch (JsonException innerEx)
                {
                    return (null, $"JSON parse error: {innerEx.Message}");
                }
            }
            
            return (null, $"JSON parse error: {ex.Message}");
        }
    }

    /// <summary>
    /// Fixes unescaped double quotes inside JSON string values.
    /// Gemini sometimes outputs quotes without escaping them.
    /// </summary>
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
                    // Starting a string
                    inString = true;
                    result.Append(c);
                }
                else
                {
                    // Could be end of string or unescaped quote inside string
                    // Check if this looks like a real string terminator:
                    // - followed by : (key end), , (value end), } (object end), ] (array end), or whitespace then one of these
                    
                    bool looksLikeStringEnd = false;
                    
                    // Skip whitespace after the quote to check what follows
                    int checkIndex = i + 1;
                    while (checkIndex < json.Length && char.IsWhiteSpace(json[checkIndex]))
                    {
                        checkIndex++;
                    }
                    
                    if (checkIndex >= json.Length)
                    {
                        looksLikeStringEnd = true; // End of JSON
                    }
                    else
                    {
                        char nextNonWhitespace = json[checkIndex];
                        // These characters indicate the string has properly ended
                        looksLikeStringEnd = nextNonWhitespace == ':' || 
                                            nextNonWhitespace == ',' || 
                                            nextNonWhitespace == '}' || 
                                            nextNonWhitespace == ']';
                    }
                    
                    if (looksLikeStringEnd)
                    {
                        // This is a real string terminator
                        inString = false;
                        result.Append(c);
                    }
                    else
                    {
                        // This is an unescaped quote inside the string - escape it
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
        // Try to find JSON in markdown code blocks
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

        // Try to find raw JSON object
        jsonStart = text.IndexOf('{');
        var jsonEnd = text.LastIndexOf('}');
        if (jsonStart >= 0 && jsonEnd > jsonStart)
        {
            return text.Substring(jsonStart, jsonEnd - jsonStart + 1);
        }

        return null;
    }

}
