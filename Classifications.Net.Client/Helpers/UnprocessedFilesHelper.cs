using Classifications.Net.Shared.Models;

namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Finds files of an analysis run that produced no successful result, so a folder can be retried.
/// </summary>
public static class UnprocessedFilesHelper
{
    /// <summary>
    /// Combines files missing from batch results with files that failed with a retryable error, de-duplicated by file ID.
    /// </summary>
    /// <param name="missingFiles">Files sent in a batch that never appeared in results or errors.</param>
    /// <param name="retryableErrorFiles">Files that failed with a retryable error (minimal DriveFile with ID and name).</param>
    /// <param name="fileMap">Optional map of the full DriveFile objects sent, used to restore details such as FolderPath.</param>
    public static List<Models.DriveFile> Collect(
        IEnumerable<Models.DriveFile>? missingFiles,
        IEnumerable<Models.DriveFile> retryableErrorFiles,
        IReadOnlyDictionary<string, Models.DriveFile>? fileMap)
    {
        var files = new Dictionary<string, Models.DriveFile>();

        foreach (var file in missingFiles ?? [])
        {
            files.TryAdd(file.Id, file);
        }

        foreach (var file in retryableErrorFiles)
        {
            var fullFile = fileMap != null && fileMap.TryGetValue(file.Id, out var mapped) ? mapped : file;
            files.TryAdd(file.Id, fullFile);
        }

        return files.Values.ToList();
    }

    /// <summary>
    /// Returns the files from <paramref name="attempted"/> that still have no successful result.
    /// </summary>
    public static List<Models.DriveFile> Remaining(
        IEnumerable<Models.DriveFile> attempted,
        IEnumerable<DocumentResult> results)
    {
        var succeededIds = new HashSet<string>(results.Select(r => r.FileId));
        return attempted.Where(f => !succeededIds.Contains(f.Id)).ToList();
    }
}
