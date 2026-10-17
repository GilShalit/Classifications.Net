using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Classifications.Net.Client.Components;

public partial class ConfigurationCard
{
    [Inject] private ILocalStorageService LocalStorage { get; set; } = default!;
    [Inject] private IGoogleAuthService AuthService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public AppSettings Settings { get; set; } = default!;
    [Parameter] public bool IsExpanded { get; set; }
    [Parameter] public EventCallback<bool> IsExpandedChanged { get; set; }
    [Parameter] public EventCallback<string> OnError { get; set; }
    [Parameter] public EventCallback OnSettingsChanged { get; set; }

    private bool settingsSaved = false;
    private bool hasSavePermission = false;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            hasSavePermission = await JS.InvokeAsync<bool>("checkSaveDirectoryPermission");
            StateHasChanged();
        }
    }

    /// <summary>
    /// Handles changes to the Batch Processing checkbox
    /// </summary>
    private async Task OnBatchProcessingChanged(ChangeEventArgs e)
    {
        Settings.UseBatchProcessing = e.Value is bool value && value;
        StateHasChanged();
        await OnSettingsChanged.InvokeAsync();
    }

    /// <summary>
    /// Clears saved folder range progress so the next run starts from the first folder.
    /// </summary>
    private async Task ResetFolderRangeProgress()
    {
        await LocalStorage.RemoveItemAsync(FolderRangeProgress.StorageKey);
    }

    private async Task SaveSettings()
    {
        try
        {
            await LocalStorage.SetItemAsync("app_settings", Settings);
            settingsSaved = true;

            // Re-initialize auth if client ID changed
            if (!string.IsNullOrEmpty(Settings.GoogleClientId))
            {
                await AuthService.InitializeAsync(Settings.GoogleClientId);
            }

            // Hide the saved message after 2 seconds
            _ = Task.Delay(2000).ContinueWith(_ =>
            {
                settingsSaved = false;
                InvokeAsync(StateHasChanged);
            });
        }
        catch (Exception ex)
        {
            await OnError.InvokeAsync($"Failed to save settings: {ex.Message}");
        }
    }

    private async Task ToggleSettings()
    {
        IsExpanded = !IsExpanded;
        await IsExpandedChanged.InvokeAsync(IsExpanded);
    }

    /// <summary>
    /// Opens a directory picker via the File System Access API and stores the handle in JS.
    /// </summary>
    private async Task BrowseLocalFolder()
    {
        try
        {
            var folderName = await JS.InvokeAsync<string?>("pickSaveDirectory");
            if (!string.IsNullOrEmpty(folderName))
            {
                Settings.LocalSavePath = folderName;
            }
            hasSavePermission = await JS.InvokeAsync<bool>("checkSaveDirectoryPermission");
            StateHasChanged();
        }
        catch (Exception ex)
        {
            await OnError.InvokeAsync($"Failed to pick folder: {ex.Message}");
        }
    }
}
