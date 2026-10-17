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
                    continue;
                }

                progress.CompletedFolders.Add(folder);
                await LocalStorage.SetItemAsync(FolderRangeProgress.StorageKey, progress);
            }

            var completed = folders.Count(progress.CompletedFolders.Contains);
            folderRangeStatus = stoppedAt != null
                ? $"Folder range stopped at {stoppedAt} ({completed}/{folders.Count} completed). Run again to resume."
                : $"Folder range finished: {completed}/{folders.Count} folders completed.";
            if (failed.Count > 0)
            {
                authError = $"Failed folders (run again to retry them): {string.Join("; ", failed)}";
            }
        }
        finally
        {
            folderPathOverride = null;
            isFolderRangeRunning = false;
            StateHasChanged();
        }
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
