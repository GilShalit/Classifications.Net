namespace Classifications.Net.Opus.Models;

/// <summary>
/// Application settings persisted in browser local storage
/// </summary>
public class AppSettings
{
    public string GoogleClientId { get; set; } = string.Empty;
    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-3-flash-preview";
    
    /// <summary>
    /// Azure Functions API base URL (e.g., "http://localhost:7071/api" or "https://your-func.azurewebsites.net/api")
    /// </summary>
    public string AzureFunctionBaseUrl { get; set; } = string.Empty;
    
    /// <summary>
    /// Whether to use Azure Functions API instead of Google Apps Script
    /// </summary>
    public bool UseAzureFunctions { get; set; } = false;
    
    [Obsolete("Use GoogleAppsScriptSequentialUrl or GoogleAppsScriptBatchUrl instead")]
    public string GoogleAppsScriptUrl { get; set; } = string.Empty;
    
    public string GoogleAppsScriptSequentialUrl { get; set; } = string.Empty;
    public string GoogleAppsScriptBatchUrl { get; set; } = string.Empty;
    
    /// <summary>
    /// URL for TrueBatchProcessing.gs script that uses Gemini Batch API
    /// </summary>
    public string GoogleAppsScriptTrueBatchUrl { get; set; } = string.Empty;
    
    public string DriveFolderId { get; set; } = string.Empty;
    public string RootFolderId { get; set; } = string.Empty;
    public int MaxFilesToProcess { get; set; } = 5;
    public int SkipFiles { get; set; } = 0;
    public string SpecificFileNames { get; set; } = string.Empty;
    
    // Retry configuration for transient failures
    public int MaxRetries { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 1000;
    
    // Batch processing configuration
    public bool UseBatchProcessing { get; set; } = false;
    
    /// <summary>
    /// Use True Batch Processing via Gemini Batch API (asynchronous server-side processing)
    /// When false and UseBatchProcessing is true, uses chunk-based processing instead
    /// </summary>
    public bool UseTrueBatchProcessing { get; set; } = false;
    
    public int BatchPollingIntervalMs { get; set; } = 30000;
    public int BatchTimeoutMinutes { get; set; } = 1200;
    public bool UseContextCaching { get; set; } = true;
    public int ContextCacheTtlSeconds { get; set; } = 7200;
    public int MaxFilesPerBatch { get; set; } = 500;
    
    /// <summary>
    /// Number of files to upload per chunk when using True Batch Processing
    /// (to avoid GAS 6-minute timeout during file upload phase)
    /// </summary>
    public int TrueBatchUploadChunkSize { get; set; } = 50;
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

