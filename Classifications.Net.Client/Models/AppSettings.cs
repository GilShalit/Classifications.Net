namespace Classifications.Net.Client.Models;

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
    /// Google Drive folder path as displayed in the Drive UI (e.g., "My Drive/Folder1/SubFolder")
    /// </summary>
    public string DriveFolderPath { get; set; } = string.Empty;

    /// <summary>
    /// Optional root folder path for export naming (e.g., "My Drive/RootFolder")
    /// </summary>
    public string RootFolderPath { get; set; } = string.Empty;
    public int MaxFilesToProcess { get; set; } = 0;
    public int SkipFiles { get; set; } = 0;
    public string SpecificFileNames { get; set; } = string.Empty;

    // Retry configuration for transient failures
    public int MaxRetries { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 1000;

    // Batch processing configuration
    public bool UseBatchProcessing { get; set; } = false;

    public int BatchPollingIntervalMs { get; set; } = 30000;
    public int BatchTimeoutMinutes { get; set; } = 1200;
    public bool UseContextCaching { get; set; } = true;
    public int ContextCacheTtlSeconds { get; set; } = 7200;

    /// <summary>
    /// Number of files to upload per chunk when using True Batch Processing
    /// </summary>
    public int TrueBatchUploadChunkSize { get; set; } = 50;

    /// <summary>
    /// When enabled, collects sample files by taking the first 2 PDF files from each sub-folder
    /// of the Drive folder path, instead of listing files from the folder directly.
    /// </summary>
    public bool UseSampling { get; set; } = false;

    /// <summary>
    /// Local folder path for auto-saving results (JSON, CSV, errors) after a successful run.
    /// Display-only — the actual directory handle is stored in JS via the File System Access API.
    /// </summary>
    public string LocalSavePath { get; set; } = string.Empty;

    /// <summary>
    /// When true, runs the analysis once per direct sub-folder of <see cref="RootFolderPath"/>
    /// whose name is between <see cref="FolderRangeFrom"/> and <see cref="FolderRangeTo"/> (inclusive).
    /// </summary>
    public bool UseFolderRange { get; set; } = false;
    public string FolderRangeFrom { get; set; } = string.Empty;
    public string FolderRangeTo { get; set; } = string.Empty;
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
