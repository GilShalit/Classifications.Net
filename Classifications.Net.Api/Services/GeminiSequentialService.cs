using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Services;

/// <summary>
/// Service for sequential document analysis using Gemini.
/// Orchestrates the flow: upload file → analyze with file_data → cleanup.
/// </summary>
public interface IGeminiSequentialService
{
    /// <summary>
    /// Analyzes a document by uploading it to Gemini, running analysis, and cleaning up.
    /// Uses file_data reference instead of inline_data for better handling of large files.
    /// </summary>
    /// <param name="fileContent">Raw file content as bytes</param>
    /// <param name="fileName">Display name for the file</param>
    /// <param name="mimeType">MIME type of the file (defaults to "application/pdf")</param>
    /// <param name="apiKey">Gemini API key</param>
    /// <param name="prompt">Analysis prompt</param>
    /// <param name="model">Gemini model to use</param>
    /// <returns>Analysis result with raw text or error</returns>
    Task<SequentialAnalysisResult> AnalyzeDocumentAsync(
        byte[] fileContent,
        string fileName,
        string mimeType,
        string apiKey,
        string prompt,
        string model);
}

public class GeminiSequentialService : IGeminiSequentialService
{
    private readonly IGeminiService _geminiService;
    private readonly ILogger<GeminiSequentialService> _logger;

    public GeminiSequentialService(IGeminiService geminiService, ILogger<GeminiSequentialService> logger)
    {
        _geminiService = geminiService;
        _logger = logger;
    }

    public async Task<SequentialAnalysisResult> AnalyzeDocumentAsync(
        byte[] fileContent,
        string fileName,
        string mimeType,
        string apiKey,
        string prompt,
        string model)
    {
        string? uploadedFileName = null;

        try
        {
            // Step 1: Upload file to Gemini
            _logger.LogInformation("Uploading file {FileName} ({MimeType}, {Size} bytes) to Gemini",
                fileName, mimeType, fileContent.Length);

            var uploadResult = await _geminiService.UploadFileAsync(fileContent, fileName, apiKey, mimeType);

            if (!uploadResult.Success)
            {
                _logger.LogError("Failed to upload file {FileName}: {Error}", fileName, uploadResult.Error);
                return SequentialAnalysisResult.Failed($"Upload failed: {uploadResult.Error}");
            }

            uploadedFileName = uploadResult.GeminiFileName;
            _logger.LogInformation("File uploaded as {GeminiFileName}, URI: {Uri}",
                uploadResult.GeminiFileName, uploadResult.GeminiFileUri);

            // Step 2: Analyze with file_data
            _logger.LogInformation("Analyzing {FileName} with model {Model}", fileName, model);

            var (rawText, error) = await _geminiService.AnalyzeWithFileDataAsync(
                uploadResult.GeminiFileUri!,
                uploadResult.MimeType!,
                apiKey,
                prompt,
                model);

            if (error != null)
            {
                _logger.LogError("Analysis failed for {FileName}: {Error}", fileName, error);
                return SequentialAnalysisResult.Failed(error);
            }

            _logger.LogInformation("Analysis completed successfully for {FileName}", fileName);
            return SequentialAnalysisResult.Succeeded(rawText!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during sequential analysis of {FileName}", fileName);
            return SequentialAnalysisResult.Failed(ex.Message);
        }
        finally
        {
            // Step 3: Cleanup - always delete the uploaded file
            if (!string.IsNullOrEmpty(uploadedFileName))
            {
                _logger.LogInformation("Cleaning up uploaded file {GeminiFileName}", uploadedFileName);
                var deleted = await _geminiService.DeleteFileAsync(uploadedFileName, apiKey);
                if (!deleted)
                {
                    _logger.LogWarning("Failed to delete uploaded file {GeminiFileName} - manual cleanup may be required",
                        uploadedFileName);
                }
            }
        }
    }
}

/// <summary>
/// Result of a sequential document analysis
/// </summary>
public class SequentialAnalysisResult
{
    public bool Success { get; init; }
    public string? RawText { get; init; }
    public string? Error { get; init; }

    public static SequentialAnalysisResult Succeeded(string rawText) =>
        new() { Success = true, RawText = rawText };

    public static SequentialAnalysisResult Failed(string error) =>
        new() { Success = false, Error = error };
}

