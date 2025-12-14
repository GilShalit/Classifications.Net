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
        string geminiModel, 
        string scriptUrl,
        string prompt);
}

public class DocumentAnalyzerService : IDocumentAnalyzerService
{
    private readonly IJSRuntime _jsRuntime;
    private readonly IGeminiResponseParserService _parserService;
    private readonly JsonSerializerOptions _jsonOptions;
    
    // Retry configuration
    private const int MaxRetries = 3;
    private const int RetryDelayMs = 1000;

    public DocumentAnalyzerService(IJSRuntime jsRuntime, IGeminiResponseParserService parserService)
    {
        _jsRuntime = jsRuntime;
        _parserService = parserService;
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
        string geminiModel, 
        string scriptUrl,
        string prompt)
    {
        DocumentError? lastError = null;
        
        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            var (result, error) = await TryAnalyzeOnceAsync(file, accessToken, geminiApiKey, geminiModel, scriptUrl, prompt);
            
            if (result != null)
            {
                return (result, null);
            }
            
            lastError = error;
            
            // Check if this error is retryable
            if (error != null && IsRetryableError(error.Error) && attempt < MaxRetries)
            {
                var delayMs = RetryDelayMs * (int)Math.Pow(2, attempt - 1);
                Console.WriteLine($"Attempt {attempt} failed for '{file.Name}': {error.Error}. Retrying in {delayMs}ms...");
                await Task.Delay(delayMs);
                continue;
            }
            
            // Non-retryable error or max retries reached
            break;
        }
        
        return (null, lastError);
    }
    
    /// <summary>
    /// Determines if an error message indicates a transient/retryable failure
    /// </summary>
    private static bool IsRetryableError(string errorMessage)
    {
        if (string.IsNullOrEmpty(errorMessage))
            return false;
            
        var retryablePatterns = new[]
        {
            "Failed to parse JSON",
            "Failed to parse Gemini response",
            "Fetch error",
            "timed out",
            "Request timed out",
            "No analysis text returned",
            "No response candidates"
        };
        
        return retryablePatterns.Any(pattern => 
            errorMessage.Contains(pattern, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(DocumentResult? Result, DocumentError? Error)> TryAnalyzeOnceAsync(
        DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string geminiModel, 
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
                geminiModel = geminiModel,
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

            // Try to parse the Gemini response as dynamic analysis
            var (analysis, parseError) = _parserService.TryParseDynamicAnalysis(analyzerResponse.RawText);
            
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
}
