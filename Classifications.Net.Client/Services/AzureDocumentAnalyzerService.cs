using System.Net.Http.Json;
using SharedApi = Classifications.Net.Shared.Api;
using Classifications.Net.Client.Models;
using SharedModels = Classifications.Net.Shared.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Service for analyzing documents via Azure Functions API
/// </summary>
public interface IAzureDocumentAnalyzerService
{
    Task<(DocumentResult? Result, DocumentError? Error)> AnalyzeDocumentAsync(
        SharedModels.DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string geminiModel, 
        string apiBaseUrl,
        string prompt,
        CancellationToken cancellationToken = default);
}

public class AzureDocumentAnalyzerService : IAzureDocumentAnalyzerService
{
    private readonly HttpClient _httpClient;
    private readonly IGeminiResponseParserService _parserService;
    
    private const int MaxRetries = 3;
    private const int RetryDelayMs = 1000;

    public AzureDocumentAnalyzerService(HttpClient httpClient, IGeminiResponseParserService parserService)
    {
        _httpClient = httpClient;
        _parserService = parserService;
    }

    public async Task<(DocumentResult? Result, DocumentError? Error)> AnalyzeDocumentAsync(
        SharedModels.DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string geminiModel, 
        string apiBaseUrl,
        string prompt,
        CancellationToken cancellationToken = default)
    {
        DocumentError? lastError = null;
        
        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (result, error) = await TryAnalyzeOnceAsync(file, accessToken, geminiApiKey, geminiModel, apiBaseUrl, prompt, cancellationToken);
            
            if (result != null)
            {
                return (result, null);
            }
            
            lastError = error;
            
            if (error != null && IsRetryableError(error.Error) && attempt < MaxRetries)
            {
                var delayMs = RetryDelayMs * (int)Math.Pow(2, attempt - 1);
                Console.WriteLine($"Attempt {attempt} failed for '{file.Name}': {error.Error}. Retrying in {delayMs}ms...");
                await Task.Delay(delayMs, cancellationToken);
                continue;
            }
            
            break;
        }
        
        return (null, lastError);
    }
    
    private static bool IsRetryableError(string errorMessage)
    {
        if (string.IsNullOrEmpty(errorMessage))
            return false;
            
        var retryablePatterns = new[]
        {
            "Failed to parse JSON",
            "Failed to parse Gemini response",
            "timed out",
            "Request timed out",
            "No analysis text returned",
            "No response candidates",
            "API error (500)",   // Internal Server Error
            "API error (502)",   // Bad Gateway
            "API error (503)",   // Service Unavailable
            "API error (504)",   // Gateway Timeout
            "ExpectedStartOfValueNotFound"  // JSON parse failure from non-JSON response
        };
        
        return retryablePatterns.Any(pattern => 
            errorMessage.Contains(pattern, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(DocumentResult? Result, DocumentError? Error)> TryAnalyzeOnceAsync(
        SharedModels.DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string geminiModel, 
        string apiBaseUrl,
        string prompt,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new SharedApi.AnalyzeDocumentRequest
            {
                FileId = file.Id,
                FileName = file.Name,
                AccessToken = accessToken,
                GeminiApiKey = geminiApiKey,
                GeminiModel = geminiModel,
                Prompt = prompt
            };

            var url = $"{apiBaseUrl.TrimEnd('/')}/analyze";

            var response = await _httpClient.PostAsJsonAsync(url, request, cancellationToken);
            
            // Check HTTP status before attempting JSON parsing
            // Azure managed API returns non-JSON error responses on timeout/failure
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                var truncatedError = errorContent.Length > 200 ? errorContent[..200] + "..." : errorContent;
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = $"API error ({(int)response.StatusCode}): {truncatedError}"
                });
            }
            
            var analyzerResponse = await response.Content.ReadFromJsonAsync<SharedApi.AnalyzeDocumentResponse>();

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

            if (string.IsNullOrEmpty(analyzerResponse.RawText))
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = "No analysis text returned from Gemini"
                });
            }

            var (analysis, parseError) = _parserService.TryParseDynamicAnalysis(analyzerResponse.RawText);
            
            if (analysis != null)
            {
                return (new DocumentResult
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Analysis = analysis,
                    RawJson = analyzerResponse.RawText,
                    ProcessedAt = DateTime.UtcNow,
                    GeminiModel = geminiModel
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // Re-throw cancellation to let the caller handle it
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

