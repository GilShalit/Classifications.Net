using System.Net.Http.Headers;
using System.Text.Json;
using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Information about a Google Drive folder
/// </summary>
public class DriveFolderInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string>? Parents { get; set; }
}

/// <summary>
/// Service for interacting with Google Drive API
/// </summary>
public interface IGoogleDriveService
{
    Task<List<DriveFile>> ListPdfFilesInFolderAsync(string folderId, string accessToken, int? maxFiles = null, int skipFiles = 0);
    Task<List<DriveFile>> GetFilesByNamesInFolderAsync(string folderId, IEnumerable<string> fileNames, string accessToken);
    Task<DriveFolderInfo?> GetFolderInfoAsync(string folderId, string accessToken);
    Task<List<string>> BuildFolderPathAsync(string analysisFolderId, string? rootFolderId, string accessToken);
}

public class GoogleDriveService : IGoogleDriveService
{
    private readonly HttpClient _httpClient;
    private const string DriveApiBaseUrl = "https://www.googleapis.com/drive/v3";

    public GoogleDriveService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>
    /// Gets folder metadata including name and parents
    /// </summary>
    public async Task<DriveFolderInfo?> GetFolderInfoAsync(string folderId, string accessToken)
    {
        var fields = "id,name,parents";
        var url = $"{DriveApiBaseUrl}/files/{folderId}?fields={Uri.EscapeDataString(fields)}";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await _httpClient.SendAsync(request);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var content = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<DriveFolderInfo>(content, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
    }

    /// <summary>
    /// Builds a path of folder names from analysis folder up to (and including) the root folder.
    /// If root folder is not an ancestor, returns only the analysis folder name.
    /// If root and analysis folder are the same, returns the folder name once.
    /// </summary>
    public async Task<List<string>> BuildFolderPathAsync(string analysisFolderId, string? rootFolderId, string accessToken)
    {
        var pathParts = new List<string>();

        // If no root folder specified, just get the analysis folder name
        if (string.IsNullOrEmpty(rootFolderId))
        {
            var folderInfo = await GetFolderInfoAsync(analysisFolderId, accessToken);
            if (folderInfo != null)
            {
                pathParts.Add(folderInfo.Name);
            }
            return pathParts;
        }

        // Same folder - return it once
        if (analysisFolderId == rootFolderId)
        {
            var folderInfo = await GetFolderInfoAsync(analysisFolderId, accessToken);
            if (folderInfo != null)
            {
                pathParts.Add(folderInfo.Name);
            }
            return pathParts;
        }

        // Recursively build path from analysis folder up to root folder
        return await BuildPathRecursiveAsync(analysisFolderId, rootFolderId, accessToken, pathParts);
    }

    private async Task<List<string>> BuildPathRecursiveAsync(
        string currentFolderId,
        string rootFolderId,
        string accessToken,
        List<string> pathParts)
    {
        var folderInfo = await GetFolderInfoAsync(currentFolderId, accessToken);
        if (folderInfo == null)
        {
            return pathParts;
        }

        // Add current folder name to the beginning of path
        pathParts.Insert(0, folderInfo.Name);

        // Check if we've reached the root folder
        if (currentFolderId == rootFolderId)
        {
            return pathParts;
        }

        // No parents means we've reached My Drive root without finding our root folder
        // In this case, return only the analysis folder (first item we added)
        if (folderInfo.Parents == null || folderInfo.Parents.Count == 0)
        {
            // Root folder was not an ancestor - return only the analysis folder name
            return new List<string> { pathParts[pathParts.Count - 1] };
        }

        var parentId = folderInfo.Parents[0];

        // If parent IS the root folder, add root and stop
        if (parentId == rootFolderId)
        {
            var rootInfo = await GetFolderInfoAsync(rootFolderId, accessToken);
            if (rootInfo != null)
            {
                pathParts.Insert(0, rootInfo.Name);
            }
            return pathParts;
        }

        // Continue up the tree
        return await BuildPathRecursiveAsync(parentId, rootFolderId, accessToken, pathParts);
    }

    /// <summary>
    /// Fetches file metadata for specific file names within a folder
    /// </summary>
    public async Task<List<DriveFile>> GetFilesByNamesInFolderAsync(string folderId, IEnumerable<string> fileNames, string accessToken)
    {
        var files = new List<DriveFile>();
        var fields = "files(id,name,mimeType,size,createdTime,modifiedTime)";

        foreach (var fileName in fileNames.Where(name => !string.IsNullOrWhiteSpace(name)))
        {
            var trimmedName = fileName.Trim();
            // Query for specific file name in the folder
            var query = $"'{folderId}' in parents and name='{trimmedName}' and trashed=false";
            var url = $"{DriveApiBaseUrl}/files?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString(fields)}";
            
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            var response = await _httpClient.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<DriveFilesListResponse>(content, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (result?.Files != null && result.Files.Count > 0)
                {
                    files.Add(result.Files[0]); // Take the first match
                }
            }
        }
        return files;
    }

    public async Task<List<DriveFile>> ListPdfFilesInFolderAsync(string folderId, string accessToken, int? maxFiles = null, int skipFiles = 0)
    {
        var allFiles = new List<DriveFile>();
        string? pageToken = null;
        
        // Calculate total files needed (skip + max) to know when to stop fetching
        var totalNeeded = skipFiles + (maxFiles ?? int.MaxValue);
        
        // Query for PDF files in the specified folder
        var query = $"'{folderId}' in parents and mimeType='application/pdf' and trashed=false";
        var fields = "files(id,name,mimeType,size,createdTime,modifiedTime),nextPageToken";
        
        do
        {
            var url = $"{DriveApiBaseUrl}/files?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString(fields)}&orderBy=name&pageSize=100";
            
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
                
                // Check if we've fetched enough files (skip + max)
                if (allFiles.Count >= totalNeeded)
                {
                    break;
                }
            }

            pageToken = result?.NextPageToken;
            
        } while (!string.IsNullOrEmpty(pageToken));

        // Apply skip and take
        var filesToReturn = allFiles.Skip(skipFiles);
        if (maxFiles.HasValue)
        {
            filesToReturn = filesToReturn.Take(maxFiles.Value);
        }
        
        return filesToReturn.ToList();
    }
}

