using Classifications.Net.Opus.Models;
using Classifications.Net.Opus.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Text.Json;

namespace Classifications.Net.Opus.Components;

public partial class ConfigurationCard
{
    [Inject] private ILocalStorageService LocalStorage { get; set; } = default!;
    [Inject] private IGoogleAuthService AuthService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public AppSettings Settings { get; set; } = default!;
    [Parameter] public bool IsExpanded { get; set; }
    [Parameter] public EventCallback<bool> IsExpandedChanged { get; set; }
    [Parameter] public EventCallback<string> OnError { get; set; }

    private bool settingsSaved = false;
    private string? sequentialApiVersion;
    private string? batchApiVersion;
    private bool isCheckingSequentialApiVersion = false;
    private bool isCheckingBatchApiVersion = false;

    protected override async Task OnInitializedAsync()
    {
        // Migrate old single URL to separate URLs if needed
        if (!string.IsNullOrEmpty(Settings.GoogleAppsScriptUrl))
        {
            if (string.IsNullOrEmpty(Settings.GoogleAppsScriptSequentialUrl))
            {
                Settings.GoogleAppsScriptSequentialUrl = Settings.GoogleAppsScriptUrl;
            }
            if (string.IsNullOrEmpty(Settings.GoogleAppsScriptBatchUrl))
            {
                Settings.GoogleAppsScriptBatchUrl = Settings.GoogleAppsScriptUrl;
            }
        }

        // Check API versions on initialization if URLs are already set
        if (!string.IsNullOrEmpty(Settings.GoogleAppsScriptSequentialUrl))
        {
            _ = CheckSequentialApiVersion();
        }
        if (!string.IsNullOrEmpty(Settings.GoogleAppsScriptBatchUrl))
        {
            _ = CheckBatchApiVersion();
        }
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
            
            // Check API versions
            _ = CheckSequentialApiVersion();
            _ = CheckBatchApiVersion();
            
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

    private async Task CheckSequentialApiVersion()
    {
        if (string.IsNullOrEmpty(Settings.GoogleAppsScriptSequentialUrl))
        {
            sequentialApiVersion = null;
            return;
        }

        isCheckingSequentialApiVersion = true;
        StateHasChanged();

        try
        {
            var response = await JS.InvokeAsync<JsonElement>("fetchApiVersion", Settings.GoogleAppsScriptSequentialUrl);
            
            if (response.TryGetProperty("success", out var success) && success.GetBoolean())
            {
                if (response.TryGetProperty("version", out var version))
                {
                    sequentialApiVersion = version.GetString();
                }
            }
            else
            {
                sequentialApiVersion = "error";
            }
        }
        catch
        {
            sequentialApiVersion = "unavailable";
        }
        finally
        {
            isCheckingSequentialApiVersion = false;
            StateHasChanged();
        }
    }

    private async Task CheckBatchApiVersion()
    {
        if (string.IsNullOrEmpty(Settings.GoogleAppsScriptBatchUrl))
        {
            batchApiVersion = null;
            return;
        }

        isCheckingBatchApiVersion = true;
        StateHasChanged();

        try
        {
            var response = await JS.InvokeAsync<JsonElement>("fetchApiVersion", Settings.GoogleAppsScriptBatchUrl);
            
            if (response.TryGetProperty("success", out var success) && success.GetBoolean())
            {
                if (response.TryGetProperty("version", out var version))
                {
                    batchApiVersion = version.GetString();
                }
            }
            else
            {
                batchApiVersion = "error";
            }
        }
        catch
        {
            batchApiVersion = "unavailable";
        }
        finally
        {
            isCheckingBatchApiVersion = false;
            StateHasChanged();
        }
    }
}
