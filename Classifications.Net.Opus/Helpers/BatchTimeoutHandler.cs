namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Handles batch processing timeout with a single-fire timer.
/// </summary>
public sealed class BatchTimeoutHandler : IDisposable
{
    private System.Timers.Timer? _timer;
    private bool _disposed;

    /// <summary>
    /// Event raised when the timeout expires.
    /// </summary>
    public event Func<Task>? OnTimeout;

    /// <summary>
    /// Gets whether the timeout timer is currently running.
    /// </summary>
    public bool IsRunning => _timer?.Enabled == true;

    /// <summary>
    /// Starts the timeout timer. Stops any existing timer first.
    /// </summary>
    /// <param name="timeoutMinutes">Timeout duration in minutes.</param>
    public void Start(int timeoutMinutes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Stop();

        _timer = new System.Timers.Timer(timeoutMinutes * 60 * 1000)
        {
            AutoReset = false
        };

        _timer.Elapsed += async (sender, e) =>
        {
            if (OnTimeout != null)
            {
                await OnTimeout.Invoke();
            }
        };

        _timer.Start();
    }

    /// <summary>
    /// Stops the timeout timer if running.
    /// </summary>
    public void Stop()
    {
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Stop();
            _disposed = true;
        }
    }
}
