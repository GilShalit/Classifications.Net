namespace Classifications.Net.Opus.Models;

/// <summary>
/// Application settings persisted in browser local storage
/// </summary>
public class AppSettings
{
    public string GoogleClientId { get; set; } = string.Empty;
    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public string GoogleAppsScriptUrl { get; set; } = string.Empty;
    public string DriveFolderId { get; set; } = string.Empty;
    public string RootFolderId { get; set; } = string.Empty;
    public int MaxFilesToProcess { get; set; } = 5;
    public int SkipFiles { get; set; } = 0;
    public string SpecificFileNames { get; set; } = string.Empty;
    
    // Retry configuration for transient failures
    public int MaxRetries { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 1000;
}

/// <summary>
/// Google authentication token with expiry information
/// </summary>
public class GoogleAuthToken
{
    public string AccessToken { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public string? Email { get; set; }
    
    public bool IsValid => !string.IsNullOrEmpty(AccessToken) && ExpiresAt > DateTime.UtcNow.AddMinutes(1);
}

