using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Validates file sizes and filters files that exceed the maximum allowed size.
/// </summary>
public static class FileSizeValidator
{
    /// <summary>
    /// Maximum file size in bytes (50 MB)
    /// </summary>
    public const long MaxFileSizeBytes = 50L * 1024 * 1024; // 52,428,800 bytes

    /// <summary>
    /// Result of file size validation containing valid files and errors for oversized files.
    /// </summary>
    /// <param name="ValidFiles">Files that are within the size limit.</param>
    /// <param name="Errors">Errors generated for files that exceed the size limit.</param>
    public readonly record struct ValidationResult(List<DriveFile> ValidFiles, List<DocumentError> Errors);

    /// <summary>
    /// Filters files by size limit, generating errors for oversized files.
    /// </summary>
    /// <param name="files">The files to validate.</param>
    /// <returns>A result containing valid files and errors for oversized files.</returns>
    public static ValidationResult ValidateFileSizes(IEnumerable<DriveFile> files)
    {
        var validFiles = new List<DriveFile>();
        var errors = new List<DocumentError>();

        foreach (var file in files)
        {
            if (IsOversized(file, out var fileSizeMB))
            {
                errors.Add(CreateOversizedError(file, fileSizeMB));
            }
            else
            {
                validFiles.Add(file);
            }
        }

        return new ValidationResult(validFiles, errors);
    }

    /// <summary>
    /// Checks if a single file exceeds the maximum size limit.
    /// </summary>
    /// <param name="file">The file to check.</param>
    /// <param name="fileSizeMB">Output: the file size in MB if oversized, 0 otherwise.</param>
    /// <returns>True if the file exceeds the size limit.</returns>
    public static bool IsOversized(DriveFile file, out double fileSizeMB)
    {
        fileSizeMB = 0;
        
        if (long.TryParse(file.Size, out var fileSizeBytes) && fileSizeBytes > MaxFileSizeBytes)
        {
            fileSizeMB = Math.Round(fileSizeBytes / (1024.0 * 1024.0), 1);
            return true;
        }
        
        return false;
    }

    /// <summary>
    /// Creates a DocumentError for an oversized file.
    /// </summary>
    /// <param name="file">The oversized file.</param>
    /// <param name="fileSizeMB">The file size in MB.</param>
    /// <returns>A DocumentError describing the size violation.</returns>
    public static DocumentError CreateOversizedError(DriveFile file, double fileSizeMB)
    {
        return new DocumentError
        {
            FileId = file.Id,
            FileName = file.Name,
            Error = $"File size ({fileSizeMB} MB) exceeds maximum file size limit of 50 MB",
            OccurredAt = DateTime.UtcNow
        };
    }
}
