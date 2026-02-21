namespace Classifications.Net.Client.Models;

/// <summary>
/// Represents progress for a single file during document processing
/// </summary>
public record FileProgress(string FileName, TimeSpan? Duration, bool IsSuccess, bool IsProcessing = false);
