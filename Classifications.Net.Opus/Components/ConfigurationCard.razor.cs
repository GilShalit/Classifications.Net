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
    private string? apiVersion;
    private bool isCheckingApiVersion = false;

    protected override async Task OnInitializedAsync()
    {
        // Check API version on initialization if URL is already set
        if (!string.IsNullOrEmpty(Settings.GoogleAppsScriptUrl))
        {
            _ = CheckApiVersion();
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
            
            // Check API version
            _ = CheckApiVersion();
            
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

    private async Task CheckApiVersion()
    {
        if (string.IsNullOrEmpty(Settings.GoogleAppsScriptUrl))
        {
            apiVersion = null;
            return;
        }

        isCheckingApiVersion = true;
        StateHasChanged();

        try
        {
            var response = await JS.InvokeAsync<JsonElement>("fetchApiVersion", Settings.GoogleAppsScriptUrl);
            
            if (response.TryGetProperty("success", out var success) && success.GetBoolean())
            {
                if (response.TryGetProperty("version", out var version))
                {
                    apiVersion = version.GetString();
                }
            }
            else
            {
                apiVersion = "error";
            }
        }
        catch
        {
            apiVersion = "unavailable";
        }
        finally
        {
            isCheckingApiVersion = false;
            StateHasChanged();
        }
    }
}
