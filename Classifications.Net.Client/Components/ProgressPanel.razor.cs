using Classifications.Net.Client.Helpers;
using Classifications.Net.Client.Models;
using Microsoft.AspNetCore.Components;

namespace Classifications.Net.Client.Components;

public partial class ProgressPanel
{
    /// <summary>
    /// List of file progress items to display
    /// </summary>
    [Parameter]
    public List<FileProgress> FileProgressList { get; set; } = new();

    /// <summary>
    /// Total number of files being processed
    /// </summary>
    [Parameter]
    public int TotalFiles { get; set; }

    /// <summary>
    /// Number of successfully processed files
    /// </summary>
    [Parameter]
    public int ProcessedCount { get; set; }

    /// <summary>
    /// Number of files with errors
    /// </summary>
    [Parameter]
    public int ErrorCount { get; set; }

    /// <summary>
    /// Whether processing is currently active
    /// </summary>
    [Parameter]
    public bool IsProcessing { get; set; }

    /// <summary>
    /// Whether the panel is expanded
    /// </summary>
    [Parameter]
    public bool IsExpanded { get; set; } = true;

    /// <summary>
    /// Event callback when expanded state changes
    /// </summary>
    [Parameter]
    public EventCallback<bool> IsExpandedChanged { get; set; }

    /// <summary>
    /// Toggle the expanded state
    /// </summary>
    private async Task ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        await IsExpandedChanged.InvokeAsync(IsExpanded);
    }

    /// <summary>
    /// Format duration for display
    /// </summary>
    private static string FormatDuration(TimeSpan duration) => TimeFormatter.FormatDuration(duration);
}
