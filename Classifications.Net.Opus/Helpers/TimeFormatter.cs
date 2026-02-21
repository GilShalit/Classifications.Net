namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Static helper class for formatting time-related values
/// </summary>
public static class TimeFormatter
{
    /// <summary>
    /// Format a duration as a human-readable string (e.g., "2m 30s" or "45s")
    /// </summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}m {duration.Seconds}s";
        }
        return $"{(int)Math.Round(duration.TotalSeconds)}s";
    }

    /// <summary>
    /// Format elapsed time as H:MM:SS or 0:MM:SS
    /// </summary>
    public static string FormatElapsedTime(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
        {
            return $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        }
        return $"0:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
    }

    /// <summary>
    /// Calculate and format estimated completion time based on progress
    /// </summary>
    /// <param name="completedCount">Number of items completed</param>
    /// <param name="totalCount">Total number of items</param>
    /// <param name="elapsedTime">Time elapsed since start</param>
    /// <returns>Formatted time string (e.g., "14:30") or "--:--" if cannot estimate</returns>
    public static string GetEstimatedCompletion(int completedCount, int totalCount, TimeSpan elapsedTime)
    {
        if (completedCount == 0 || totalCount == 0 || elapsedTime.TotalSeconds < 1)
        {
            return "--:--";
        }

        var percentComplete = (double)completedCount / totalCount;
        if (percentComplete >= 1.0)
        {
            return "Done";
        }

        // Estimate total time based on current progress
        var estimatedTotalSeconds = elapsedTime.TotalSeconds / percentComplete;
        var remainingSeconds = estimatedTotalSeconds - elapsedTime.TotalSeconds;
        var estimatedCompletionTime = DateTime.Now.AddSeconds(remainingSeconds);

        return estimatedCompletionTime.ToString("HH:mm");
    }
}
