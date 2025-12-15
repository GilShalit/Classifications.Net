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
    [Parameter] public EventCallback OnSettingsChanged { get; set; }

    private bool settingsSaved = false;
    private string? sequentialApiVersion;
    private string? batchApiVersion;
    private string? trueBatchApiVersion;
    private bool isCheckingSequentialApiVersion = false;
    private bool isCheckingBatchApiVersion = false;
    private bool isCheckingTrueBatchApiVersion = false;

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

        // Auto-enable True Batch when Batch Processing is enabled
        if (Settings.UseBatchProcessing)
        {
            Settings.UseTrueBatchProcessing = true;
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
        if (!string.IsNullOrEmpty(Settings.GoogleAppsScriptTrueBatchUrl))
        {
            _ = CheckTrueBatchApiVersion();
        }
    }

    /// <summary>
    /// Handles changes to the Batch Processing checkbox - auto-enables True Batch mode
    /// </summary>
    private async Task OnBatchProcessingChanged(ChangeEventArgs e)
    {
        Settings.UseBatchProcessing = e.Value is bool value && value;
        if (Settings.UseBatchProcessing)
        {
            Settings.UseTrueBatchProcessing = true; // Auto-enable True Batch
        }
        StateHasChanged();
        await OnSettingsChanged.InvokeAsync(); // Notify parent to re-evaluate state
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
            _ = CheckTrueBatchApiVersion();
            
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

    private async Task CheckTrueBatchApiVersion()
    {
        if (string.IsNullOrEmpty(Settings.GoogleAppsScriptTrueBatchUrl))
        {
            trueBatchApiVersion = null;
            return;
        }

        isCheckingTrueBatchApiVersion = true;
        StateHasChanged();

        try
        {
            var response = await JS.InvokeAsync<JsonElement>("fetchApiVersion", Settings.GoogleAppsScriptTrueBatchUrl);
            
            if (response.TryGetProperty("success", out var success) && success.GetBoolean())
            {
                if (response.TryGetProperty("version", out var version))
                {
                    trueBatchApiVersion = version.GetString();
                }
            }
            else
            {
                trueBatchApiVersion = "error";
            }
        }
        catch
        {
            trueBatchApiVersion = "unavailable";
        }
        finally
        {
            isCheckingTrueBatchApiVersion = false;
            StateHasChanged();
        }
    }
}
