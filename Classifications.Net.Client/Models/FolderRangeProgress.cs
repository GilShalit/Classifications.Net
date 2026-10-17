namespace Classifications.Net.Client.Models;

/// <summary>
/// Folders completed in a folder range run, stored in localStorage so a later run can resume.
/// </summary>
public class FolderRangeProgress
{
    public const string StorageKey = "folder_range_progress";

    public string RootFolderPath { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public List<string> CompletedFolders { get; set; } = new();
}
