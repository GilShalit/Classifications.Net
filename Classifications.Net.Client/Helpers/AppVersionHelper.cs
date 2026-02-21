using System.Reflection;

namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Provides application version information.
/// </summary>
public static class AppVersionHelper
{
    /// <summary>
    /// Gets the application version from assembly metadata.
    /// Falls back to assembly version if informational version is not available.
    /// </summary>
    public static string Version => Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "1.0.0";
}
