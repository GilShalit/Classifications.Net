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

    /// <summary>
    /// Resolves a human-readable Drive path (e.g., "My Drive/Folder1/SubFolder" or "Shared with me/Folder1/SubFolder")
    /// to a Google Drive folder ID.
    /// </summary>
    Task<string?> ResolveFolderPathAsync(string folderPath, string accessToken);

    /// <summary>
    /// Lists immediate sub-folders of a given folder.
    /// </summary>
    Task<List<DriveFolderInfo>> ListSubFoldersAsync(string parentFolderId, string accessToken);

    /// <summary>
    /// Collects sample PDF files by taking the first <paramref name="filesPerFolder"/> files from each sub-folder.
    /// </summary>
    Task<List<DriveFile>> ListSampledFilesAsync(string parentFolderId, string accessToken, int filesPerFolder = 2);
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
    /// Resolves a human-readable Drive path to a folder ID.
    /// Supports paths starting with "My Drive" (maps to root) or "Shared with me".
    /// Example: "My Drive/Folder1/SubFolder" or "Shared with me/Project/Docs"
    /// </summary>
    public async Task<string?> ResolveFolderPathAsync(string folderPath, string accessToken)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return null;

        var segments = folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
            return null;

        var root = segments[0];
        var isSharedWithMe = root.Equals("Shared with me", StringComparison.OrdinalIgnoreCase);
        var isMyDrive = root.Equals("My Drive", StringComparison.OrdinalIgnoreCase);

        if (!isMyDrive && !isSharedWithMe)
            throw new ArgumentException($"Path must start with 'My Drive' or 'Shared with me'. Got: '{root}'");

        // If only the root segment, return root or null for shared
        if (segments.Length == 1)
        {
            if (isMyDrive) return "root";
            throw new ArgumentException("'Shared with me' requires at least one subfolder in the path.");
        }

        // For "Shared with me", the first subfolder must be found via sharedWithMe query
        var remainingSegments = segments.Skip(1).ToArray();

        string currentFolderId;
        int startIndex;

        if (isSharedWithMe)
        {
            // Search for the first folder by name among items shared with the user
            var firstFolder = await FindSharedFolderByNameAsync(remainingSegments[0], accessToken);
            if (firstFolder == null)
                return null;

            currentFolderId = firstFolder;
            startIndex = 1;
        }
        else
        {
            // "My Drive" — start from root
            currentFolderId = "root";
            startIndex = 0;
        }

        // Walk through remaining path segments
        for (var i = startIndex; i < remainingSegments.Length; i++)
        {
            var childId = await FindChildFolderByNameAsync(currentFolderId, remainingSegments[i], accessToken);
            if (childId == null)
                return null;

            currentFolderId = childId;
        }

        return currentFolderId;
    }

    /// <summary>
    /// Finds a folder shared with the current user by name.
    /// </summary>
    private async Task<string?> FindSharedFolderByNameAsync(string folderName, string accessToken)
    {
        var query = $"sharedWithMe=true and name='{EscapeDriveQuery(folderName)}' and mimeType='application/vnd.google-apps.folder' and trashed=false";
        var fields = "files(id,name)";
        var url = $"{DriveApiBaseUrl}/files?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString(fields)}&pageSize=1";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await _httpClient.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            return null;

        var content = await response.Content.ReadAsStringAsync();
        var result = JsonSerializer.Deserialize<DriveFilesListResponse>(content, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });

        return result?.Files?.FirstOrDefault()?.Id;
    }

    /// <summary>
    /// Finds a child folder by name within a parent folder.
    /// </summary>
    private async Task<string?> FindChildFolderByNameAsync(string parentFolderId, string folderName, string accessToken)
    {
        var query = $"'{parentFolderId}' in parents and name='{EscapeDriveQuery(folderName)}' and mimeType='application/vnd.google-apps.folder' and trashed=false";
        var fields = "files(id,name)";
        var url = $"{DriveApiBaseUrl}/files?q={Uri.EscapeDataString(query)}&fields={Uri.EscapeDataString(fields)}&pageSize=1";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await _httpClient.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            return null;

        var content = await response.Content.ReadAsStringAsync();
        var result = JsonSerializer.Deserialize<DriveFilesListResponse>(content, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });

        return result?.Files?.FirstOrDefault()?.Id;
    }

    /// <summary>
    /// Escapes single quotes in folder names for Google Drive API queries.
    /// </summary>
    private static string EscapeDriveQuery(string value)
    {
        return value.Replace("'", "\\'");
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

        // Calculate total files needed (skip + max) to know when to stop fetching
        var totalNeeded = skipFiles + (maxFiles ?? int.MaxValue);

        await CollectPdfFilesRecursiveAsync(folderId, string.Empty, accessToken, allFiles, totalNeeded);

        // Apply skip and take
        var filesToReturn = allFiles.Skip(skipFiles);
        if (maxFiles.HasValue)
        {
            filesToReturn = filesToReturn.Take(maxFiles.Value);
        }

        return filesToReturn.ToList();
    }

    /// <summary>
    /// Adds the PDFs in a folder (by name), then descends into its sub-folders (by name),
    /// stopping once <paramref name="totalNeeded"/> files have been collected.
    /// Each file's <see cref="DriveFile.FolderPath"/> is set to <paramref name="relativePath"/>.
    /// </summary>
    private async Task CollectPdfFilesRecursiveAsync(string folderId, string relativePath, string accessToken, List<DriveFile> allFiles, int totalNeeded)
    {
        string? pageToken = null;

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
                foreach (var file in result.Files)
                {
                    file.FolderPath = relativePath;
                }
                allFiles.AddRange(result.Files);

                // Check if we've fetched enough files (skip + max)
                if (allFiles.Count >= totalNeeded)
                {
                    return;
                }
            }

            pageToken = result?.NextPageToken;

        } while (!string.IsNullOrEmpty(pageToken));

        foreach (var subFolder in await ListSubFoldersAsync(folderId, accessToken))
        {
            var subPath = string.IsNullOrEmpty(relativePath) ? subFolder.Name : $"{relativePath}/{subFolder.Name}";
            await CollectPdfFilesRecursiveAsync(subFolder.Id, subPath, accessToken, allFiles, totalNeeded);
            if (allFiles.Count >= totalNeeded)
            {
                return;
            }
        }
    }

    /// <inheritdoc />
    public async Task<List<DriveFolderInfo>> ListSubFoldersAsync(string parentFolderId, string accessToken)
    {
        var folders = new List<DriveFolderInfo>();
        string? pageToken = null;

        var query = $"'{parentFolderId}' in parents and mimeType='application/vnd.google-apps.folder' and trashed=false";
        var fields = "files(id,name,parents),nextPageToken";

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
                throw new Exception($"Failed to list sub-folders: {response.StatusCode} - {errorContent}");
            }

            var content = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<SubFoldersListResponse>(content, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (result?.Files != null)
            {
                folders.AddRange(result.Files);
            }

            pageToken = result?.NextPageToken;

        } while (!string.IsNullOrEmpty(pageToken));

        return folders;
    }

    /// <inheritdoc />
    public async Task<List<DriveFile>> ListSampledFilesAsync(string parentFolderId, string accessToken, int filesPerFolder = 2)
    {
        var subFolders = await ListSubFoldersAsync(parentFolderId, accessToken);
        var sampledFiles = new List<DriveFile>();

        foreach (var folder in subFolders)
        {
            var files = await ListPdfFilesInFolderAsync(folder.Id, accessToken, maxFiles: filesPerFolder, skipFiles: 0);
            foreach (var file in files)
            {
                file.FolderPath = string.IsNullOrEmpty(file.FolderPath) ? folder.Name : $"{folder.Name}/{file.FolderPath}";
            }
            sampledFiles.AddRange(files);
        }

        return sampledFiles;
    }

    /// <summary>
    /// Response wrapper for sub-folder listing from Google Drive API
    /// </summary>
    private class SubFoldersListResponse
    {
        public List<DriveFolderInfo>? Files { get; set; }
        public string? NextPageToken { get; set; }
    }
}

