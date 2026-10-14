using Classifications.Net.Shared.Models;

namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Detects files that were sent in a batch but received no result (neither success nor error).
/// </summary>
public static class MissingBatchFilesDetector
{
    /// <summary>
    /// Compares the file map of sent files against results and errors to find missing files.
    /// </summary>
    /// <param name="fileMap">Dictionary mapping file IDs to DriveFile objects for all files sent in the batch.</param>
    /// <param name="results">Successfully processed document results.</param>
    /// <param name="errors">Document processing errors.</param>
    /// <returns>List of DriveFile objects that were sent but never appeared in results or errors.</returns>
    public static List<Models.DriveFile> Detect(
        Dictionary<string, Models.DriveFile>? fileMap,
        IEnumerable<DocumentResult> results,
        IEnumerable<DocumentError> errors)
    {
        if (fileMap == null || fileMap.Count == 0)
            return [];

        var analyzedFileIds = new HashSet<string>(
            results.Select(r => r.FileId)
                .Concat(errors.Select(e => e.FileId)));

        return fileMap
            .Where(kvp => !analyzedFileIds.Contains(kvp.Key))
            .Select(kvp => kvp.Value)
            .ToList();
    }
}
