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
        string scriptUrl);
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
        string scriptUrl)
    {
        try
        {
            // Prepare request payload for Google Apps Script
            var payload = new
            {
                fileId = file.Id,
                accessToken = accessToken,
                geminiApiKey = geminiApiKey
            };

            // Call Apps Script via JavaScript (handles CORS/redirects properly)
            var response = await _jsRuntime.InvokeAsync<JsonElement>("callAppsScript", scriptUrl, payload);
            
            // Parse the response
            var analyzerResponse = JsonSerializer.Deserialize<AnalyzerResponse>(response.GetRawText(), _jsonOptions);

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
                    Error = $"Failed to parse Gemini response: {parseError}"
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
