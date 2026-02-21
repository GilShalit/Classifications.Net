using Classifications.Net.Client.Helpers;
using Microsoft.AspNetCore.Components;

namespace Classifications.Net.Client.Components;

/// <summary>
/// Component for displaying processing statistics
/// </summary>
public partial class StatisticsCard : ComponentBase
{
    /// <summary>
    /// Total number of files to process
    /// </summary>
    [Parameter]
    public int TotalFiles { get; set; }

    /// <summary>
    /// Number of successfully processed files
    /// </summary>
    [Parameter]
    public int ProcessedCount { get; set; }

    /// <summary>
    /// Number of files that failed processing
    /// </summary>
    [Parameter]
    public int ErrorCount { get; set; }

    /// <summary>
    /// Elapsed time since processing started
    /// </summary>
    [Parameter]
    public TimeSpan ElapsedTime { get; set; }

    /// <summary>
    /// Whether processing is currently active
    /// </summary>
    [Parameter]
    public bool IsProcessing { get; set; }

    /// <summary>
    /// Get estimated time to completion
    /// </summary>
    private string GetEstimatedCompletion()
    {
        return TimeFormatter.GetEstimatedCompletion(
            ProcessedCount + ErrorCount, 
            TotalFiles, 
            ElapsedTime);
    }
}
