using System.Net;
using Classifications.Net.Api.Services;
using Classifications.Net.Shared.Api;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Functions;

/// <summary>
/// Azure Function for sequential document analysis
/// </summary>
public class AnalyzeDocumentFunction
{
    private readonly IGoogleDriveService _driveService;
    private readonly IGeminiService _geminiService;
    private readonly ILogger<AnalyzeDocumentFunction> _logger;

    public AnalyzeDocumentFunction(
        IGoogleDriveService driveService,
        IGeminiService geminiService,
        ILogger<AnalyzeDocumentFunction> logger)
    {
        _driveService = driveService;
        _geminiService = geminiService;
        _logger = logger;
    }

    [Function("Welcome")]
    public async Task<HttpResponseData> Welcome(
    [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "")] HttpRequestData req)
    {
        _logger.LogInformation("Welcome endpoint triggered");

        var response = req.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Content-Type", "text/plain; charset=utf-8");
        await response.WriteStringAsync("Welcome to the Classifications.Net API!");
        return response;
    }
    
    [Function("AnalyzeDocument")]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "analyze")] HttpRequestData req)
    {
        _logger.LogInformation("AnalyzeDocument function triggered");
        
        try
        {
            var request = await req.ReadFromJsonAsync<AnalyzeDocumentRequest>();
            
            if (request == null)
            {
                return await CreateErrorResponseAsync(req, HttpStatusCode.BadRequest, "Invalid request body");
            }
            
            if (string.IsNullOrEmpty(request.FileId) || 
                string.IsNullOrEmpty(request.AccessToken) ||
                string.IsNullOrEmpty(request.GeminiApiKey) ||
                string.IsNullOrEmpty(request.Prompt))
            {
                return await CreateErrorResponseAsync(req, HttpStatusCode.BadRequest, 
                    "Missing required fields: fileId, accessToken, geminiApiKey, and prompt are required");
            }
            
            // Download file from Google Drive
            _logger.LogInformation("Downloading file {FileId} from Drive", request.FileId);
            var downloadResult = await _driveService.DownloadFileAsBase64Async(request.FileId, request.AccessToken);
            
            if (downloadResult == null)
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.OK, new AnalyzeDocumentResponse
                {
                    Success = false,
                    FileId = request.FileId,
                    FileName = request.FileName,
                    Error = "Failed to download file from Google Drive"
                });
            }
            
            // Analyze with Gemini
            _logger.LogInformation("Analyzing file {FileName} with Gemini model {Model}", 
                request.FileName, request.GeminiModel);
            
            var (rawText, error) = await _geminiService.AnalyzeDocumentAsync(
                downloadResult.Value.Base64Content,
                downloadResult.Value.MimeType,
                request.GeminiApiKey,
                request.Prompt,
                request.GeminiModel);
            
            if (error != null)
            {
                return await CreateJsonResponseAsync(req, HttpStatusCode.OK, new AnalyzeDocumentResponse
                {
                    Success = false,
                    FileId = request.FileId,
                    FileName = request.FileName,
                    Error = error
                });
            }
            
            return await CreateJsonResponseAsync(req, HttpStatusCode.OK, new AnalyzeDocumentResponse
            {
                Success = true,
                FileId = request.FileId,
                FileName = request.FileName,
                RawText = rawText,
                ProcessedAt = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in AnalyzeDocument function");
            return await CreateErrorResponseAsync(req, HttpStatusCode.InternalServerError, ex.Message);
        }
    }
    
    private static async Task<HttpResponseData> CreateJsonResponseAsync<T>(
        HttpRequestData req, HttpStatusCode statusCode, T body)
    {
        var response = req.CreateResponse(statusCode);
        await response.WriteAsJsonAsync(body);
        return response;
    }
    
    private static async Task<HttpResponseData> CreateErrorResponseAsync(
        HttpRequestData req, HttpStatusCode statusCode, string message)
    {
        return await CreateJsonResponseAsync(req, statusCode, new AnalyzeDocumentResponse
        {
            Success = false,
            Error = message
        });
    }
}

