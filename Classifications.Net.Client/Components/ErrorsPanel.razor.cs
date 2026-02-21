using Classifications.Net.Client.Models;
using Microsoft.AspNetCore.Components;

namespace Classifications.Net.Client.Components;

public partial class ErrorsPanel
{
    /// <summary>
    /// List of document errors to display
    /// </summary>
    [Parameter]
    public List<DocumentError> Errors { get; set; } = new();

    /// <summary>
    /// Indicates whether processing is currently active
    /// </summary>
    [Parameter]
    public bool IsProcessing { get; set; }

    /// <summary>
    /// Callback invoked when the Retry button is clicked
    /// </summary>
    [Parameter]
    public EventCallback OnRetryFailed { get; set; }

    private async Task HandleRetryClick()
    {
        await OnRetryFailed.InvokeAsync();
    }
}
