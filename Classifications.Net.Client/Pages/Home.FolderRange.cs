using Classifications.Net.Client.Helpers;
using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using Microsoft.JSInterop;

namespace Classifications.Net.Client.Pages;

/// <summary>
/// Folder range runs: one analysis run per sub-folder of the root folder within a name range,
/// with results auto-saved after each folder.
/// </summary>
public partial class Home
{
    // When set, replaces settings.DriveFolderPath for the current run
    private string? folderPathOverride;
    private bool isFolderRangeRunning;
    private bool folderRangeCancelRequested;
    private string? folderRangeStatus;
    // Lists completed folders that still have unprocessed files
    private string? folderRangePartialNotice;

    // File names listed per partial folder in the notice
    private const int MaxListedUnprocessedFiles = 20;

    // Consecutive folder failures that stop the range run, since they usually share an
    // account-level cause (storage, quota, key) that later folders would hit too
    private const int MaxConsecutiveFolderFailures = 2;

    private bool CanStartFolderRange =>
        AuthService.IsAuthenticated &&
        IsBackendConfigured() &&
        !string.IsNullOrEmpty(settings.GeminiApiKey) &&
        !settings.UseSampling &&
        !string.IsNullOrWhiteSpace(settings.RootFolderPath) &&
        !string.IsNullOrWhiteSpace(settings.FolderRangeFrom) &&
        !string.IsNullOrWhiteSpace(settings.FolderRangeTo) &&
        currentSchema != null;

    /// <summary>
    /// Runs the analysis for each sub-folder of RootFolderPath whose name is in [FolderRangeFrom, FolderRangeTo].
    /// Folders completed earlier for the same root and range are skipped.
    /// </summary>
    private async Task StartFolderRangeAnalysis()
    {
        if (!CanStartFolderRange || isProcessing || isFolderRangeRunning) return;

        authError = null;
        folderRangePartialNotice = null;
        folderRangeCancelRequested = false;

        if (!await JS.InvokeAsync<bool>("hasLocalSaveDirectory"))
        {
            authError = "Select a Local Save Folder first — folder range results are saved after each folder.";
            return;
        }

        var root = settings.RootFolderPath.Trim().TrimEnd('/');
        var from = settings.FolderRangeFrom.Trim();
        var to = settings.FolderRangeTo.Trim();

        isFolderRangeRunning = true;
        folderRangeStatus = "Listing folders...";
        StateHasChanged();

        try
        {
            var rootId = await ResolveDriveFolderIdAsync(root, "Root Folder Path");
            if (rootId == null)
            {
                folderRangeStatus = null;
                return;
            }

            List<DriveFolderInfo> subFolders;
            try
            {
                subFolders = await DriveService.ListSubFoldersAsync(rootId, AuthService.CurrentToken!.AccessToken);
            }
            catch (Exception ex)
            {
                authError = $"Failed to list sub-folders of {root}: {ex.Message}";
                folderRangeStatus = null;
                return;
            }

            var folders = FolderRangeHelper.SelectInRange(subFolders.Select(f => f.Name), from, to);
            if (folders.Count == 0)
            {
                authError = $"No sub-folders of {root} between {from} and {to}";
                folderRangeStatus = null;
                return;
            }

            var progress = await LoadFolderRangeProgressAsync(root, from, to);
            var skipped = folders.Count(progress.CompletedFolders.Contains);
            var failed = new List<string>();
            string? stoppedAt = null;
            int consecutiveFailures = 0;

            for (int i = 0; i < folders.Count; i++)
            {
                var folder = folders[i];
                if (progress.CompletedFolders.Contains(folder)) continue;
                if (folderRangeCancelRequested) { stoppedAt = folder; break; }

                folderRangeStatus = $"Folder {i + 1}/{folders.Count}: {folder}" +
                    (skipped > 0 ? $" ({skipped} completed earlier, skipped)" : "");
                folderPathOverride = $"{root}/{folder}";
                authError = null;
                StateHasChanged();

                await StartAnalysis();

                if (folderRangeCancelRequested || authError == SessionExpiredMessage)
                {
                    stoppedAt = folder;
                    break;
                }
                if (authError != null)
                {
                    failed.Add($"{folder}: {authError}");
                    if (++consecutiveFailures >= MaxConsecutiveFolderFailures)
                    {
                        stoppedAt = folder;
                        break;
                    }
                    continue;
                }

                consecutiveFailures = 0;

                // Retry files with no result once (e.g. uploads refused when File API storage filled up)
                var unprocessed = GetUnprocessedFiles();
                string? retryError = null;
                if (unprocessed.Count > 0)
                {
                    folderRangeStatus = $"Folder {i + 1}/{folders.Count}: {folder} — retrying {unprocessed.Count} unprocessed file(s)";
                    StateHasChanged();

                    if (settings.UseBatchProcessing)
                    {
                        pendingRetryFiles = unprocessed;
                    }
                    await StartAnalysis(isRetry: true);

                    // A failed retry keeps the folder's first-pass results; the files stay listed as unprocessed
                    retryError = authError;
                    if (retryError != null)
                    {
                        Console.WriteLine($"[FolderRange] Retry for {folder} failed: {retryError}");
                    }
                    authError = null;
                    unprocessed = UnprocessedFilesHelper.Remaining(unprocessed, results);
                }

                // Saved once per folder (after the retry) so a folder doesn't produce two result files
                await AutoSaveResultsAsync();

                if (unprocessed.Count > 0)
                {
                    progress.PartialFolders[folder] = unprocessed.Select(f => f.Name).ToList();
                }
                else
                {
                    progress.PartialFolders.Remove(folder);
                }
                progress.CompletedFolders.Add(folder);
                await LocalStorage.SetItemAsync(FolderRangeProgress.StorageKey, progress);

                if (folderRangeCancelRequested || retryError == SessionExpiredMessage)
                {
                    authError = retryError;
                    stoppedAt = folder;
                    break;
                }
            }

            var completed = folders.Count(progress.CompletedFolders.Contains);
            var stopReason = consecutiveFailures >= MaxConsecutiveFolderFailures
                ? $" after {consecutiveFailures} consecutive failed folders"
                : "";
            folderRangeStatus = stoppedAt != null
                ? $"Folder range stopped at {stoppedAt}{stopReason} ({completed}/{folders.Count} completed). Run again to resume."
                : $"Folder range finished: {completed}/{folders.Count} folders completed.";
            if (failed.Count > 0)
            {
                authError = $"Failed folders (run again to retry them): {string.Join("; ", failed)}";
            }

            var partial = folders
                .Where(progress.PartialFolders.ContainsKey)
                .Select(f => DescribePartialFolder(f, progress.PartialFolders[f]))
                .ToList();
            folderRangePartialNotice = partial.Count > 0
                ? $"Folders completed with unprocessed files (after one automatic retry): {string.Join("; ", partial)}"
                : null;
        }
        finally
        {
            folderPathOverride = null;
            isFolderRangeRunning = false;
            StateHasChanged();
        }
    }

    /// <summary>
    /// Files of the last run with no result: missing from batch results or failed with a retryable error.
    /// </summary>
    private List<DriveFile> GetUnprocessedFiles()
    {
        return UnprocessedFilesHelper.Collect(missingBatchFiles, GetRetryableFiles(), currentBatchFileMap);
    }

    private static string DescribePartialFolder(string folder, List<string> fileNames)
    {
        var listed = string.Join(", ", fileNames.Take(MaxListedUnprocessedFiles));
        var more = fileNames.Count > MaxListedUnprocessedFiles
            ? $", +{fileNames.Count - MaxListedUnprocessedFiles} more"
            : "";
        return $"{folder}: {fileNames.Count} file(s) ({listed}{more})";
    }

    private async Task<FolderRangeProgress> LoadFolderRangeProgressAsync(string root, string from, string to)
    {
        var stored = await LocalStorage.GetItemAsync<FolderRangeProgress>(FolderRangeProgress.StorageKey);
        if (stored != null &&
            string.Equals(stored.RootFolderPath, root, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(stored.From, from, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(stored.To, to, StringComparison.OrdinalIgnoreCase))
        {
            return stored;
        }
        return new FolderRangeProgress { RootFolderPath = root, From = from, To = to };
    }
}
