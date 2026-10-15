using System.Text.Json.Serialization;

namespace Classifications.Net.Client.Models;

/// <summary>
/// Represents a file from Google Drive
/// </summary>
public class DriveFile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
    
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
    
    [JsonPropertyName("mimeType")]
    public string MimeType { get; set; } = string.Empty;
    
    [JsonPropertyName("size")]
    public string? Size { get; set; }
    
    [JsonPropertyName("createdTime")]
    public DateTime? CreatedTime { get; set; }
    
    [JsonPropertyName("modifiedTime")]
    public DateTime? ModifiedTime { get; set; }

    /// <summary>
    /// Sub-folder path relative to the analyzed folder (e.g., "B002_F010"); empty for files directly in it
    /// </summary>
    [JsonPropertyName("folderPath")]
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets the file size formatted for display
    /// </summary>
    public string FormattedSize
    {
        get
        {
            if (string.IsNullOrEmpty(Size) || !long.TryParse(Size, out var bytes))
                return "Unknown";
            
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        }
    }
}

/// <summary>
/// Response from Google Drive API files.list endpoint
/// </summary>
public class DriveFilesListResponse
{
    [JsonPropertyName("files")]
    public List<DriveFile> Files { get; set; } = new();
    
    [JsonPropertyName("nextPageToken")]
    public string? NextPageToken { get; set; }
}

