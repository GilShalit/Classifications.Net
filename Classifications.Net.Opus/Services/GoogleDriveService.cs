using System.Net.Http.Headers;
using System.Text.Json;
using Classifications.Net.Opus.Models;

namespace Classifications.Net.Opus.Services;

/// <summary>
/// Service for interacting with Google Drive API
/// </summary>
public interface IGoogleDriveService
{
    Task<List<DriveFile>> ListPdfFilesInFolderAsync(string folderId, string accessToken, int? maxFiles = null);
}

public class GoogleDriveService : IGoogleDriveService
{
    private readonly HttpClient _httpClient;
    private const string DriveApiBaseUrl = "https://www.googleapis.com/drive/v3";

    public GoogleDriveService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<List<DriveFile>> ListPdfFilesInFolderAsync(string folderId, string accessToken, int? maxFiles = null)
    {
        var allFiles = new List<DriveFile>();
        string? pageToken = null;
        
        // Query for PDF files in the specified folder
        var query = $"'{folderId}' in parents and mimeType='application/pdf' and trashed=false";
        var fields = "files(id,name,mimeType,size,createdTime,modifiedTime),nextPageToken";
        
        do
        {
            var url = $"{DriveApiBaseUrl}/files?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString(fields)}&pageSize=100";
            
            if (!string.IsNullOrEmpty(pageToken))
            {
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            }

            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            var response = await _httpClient.SendAsync(request);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                throw new Exception($"Failed to list files from Drive: {response.StatusCode} - {errorContent}");
            }

            var content = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<DriveFilesListResponse>(content, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (result?.Files != null)
            {
                allFiles.AddRange(result.Files);
                
                // Check if we've reached the max files limit
                if (maxFiles.HasValue && allFiles.Count >= maxFiles.Value)
                {
                    return allFiles.Take(maxFiles.Value).ToList();
                }
            }

            pageToken = result?.NextPageToken;
            
        } while (!string.IsNullOrEmpty(pageToken));

        return allFiles;
    }
}

