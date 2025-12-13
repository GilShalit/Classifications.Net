using Classifications.Net.Opus.Helpers;
using Classifications.Net.Opus.Models;
using Microsoft.AspNetCore.Components;

namespace Classifications.Net.Opus.Components;

public partial class BatchStatusPanel
{
    /// <summary>
    /// The current batch processing state
    /// </summary>
    [Parameter]
    public BatchProcessingState? BatchState { get; set; }

    /// <summary>
    /// Formats elapsed time to a human-readable string
    /// </summary>
    /// <param name="elapsed">The elapsed time span</param>
    /// <returns>Formatted time string (e.g., "1m 23s")</returns>
    private static string FormatElapsedTime(TimeSpan elapsed) => TimeFormatter.FormatElapsedTime(elapsed);
}
