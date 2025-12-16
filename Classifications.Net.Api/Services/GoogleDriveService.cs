using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

namespace Classifications.Net.Api.Services;

/// <summary>
/// Service for downloading files from Google Drive using OAuth access token
/// </summary>
public interface IGoogleDriveService
{
    /// <summary>
    /// Downloads a file from Google Drive and returns it as base64
    /// </summary>
    Task<(byte[] Content, string MimeType)?> DownloadFileAsync(string fileId, string accessToken);
    
    /// <summary>
    /// Downloads a file from Google Drive and returns it as base64 string
    /// </summary>
    Task<(string Base64Content, string MimeType)?> DownloadFileAsBase64Async(string fileId, string accessToken);
}

public class GoogleDriveService : IGoogleDriveService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<GoogleDriveService> _logger;

    public GoogleDriveService(HttpClient httpClient, ILogger<GoogleDriveService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<(byte[] Content, string MimeType)?> DownloadFileAsync(string fileId, string accessToken)
    {
        try
        {
            var url = $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media";
            
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            
            var response = await _httpClient.SendAsync(request);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                _logger.LogError("Drive API error ({StatusCode}): {Error}", response.StatusCode, errorContent);
                return null;
            }
            
            var content = await response.Content.ReadAsByteArrayAsync();
            var mimeType = response.Content.Headers.ContentType?.MediaType ?? "application/pdf";
            
            return (content, mimeType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download file {FileId} from Drive", fileId);
            return null;
        }
    }

    public async Task<(string Base64Content, string MimeType)?> DownloadFileAsBase64Async(string fileId, string accessToken)
    {
        var result = await DownloadFileAsync(fileId, accessToken);
        if (result == null)
            return null;
        
        var base64 = Convert.ToBase64String(result.Value.Content);
        return (base64, result.Value.MimeType);
    }
}

