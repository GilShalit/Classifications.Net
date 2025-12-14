using Classifications.Net.Opus.Helpers;
using Classifications.Net.Opus.Models;
using Classifications.Net.Opus.Services;
using Classifications.Net.Opus.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using System.Reflection;
using System.Text.Json;

namespace Classifications.Net.Opus.Pages;

public partial class Home : IDisposable
{
    [Inject] private IGoogleAuthService AuthService { get; set; } = default!;
    [Inject] private IGoogleDriveService DriveService { get; set; } = default!;
    [Inject] private IDocumentAnalyzerService AnalyzerService { get; set; } = default!;
    [Inject] private ILocalStorageService LocalStorage { get; set; } = default!;
    [Inject] private ISchemaStorageService SchemaStorage { get; set; } = default!;
    [Inject] private IPromptGeneratorService PromptGenerator { get; set; } = default!;
    [Inject] private ICsvExportService CsvExportService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    // Maximum file size in bytes (50 MB)
    private const long MaxFileSizeBytes = 50L * 1024 * 1024; // 52,428,800 bytes

    // App version from assembly
    private static string AppVersion => Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] 
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() 
        ?? "1.0.0";

    private AppSettings settings = new();
    private List<DocumentResult> results = new();
    private List<DocumentError> errors = new();
    private List<FileProgress> fileProgressList = new();
    
    private bool settingsExpanded = true;
    private bool isSigningIn = false;
    private bool isProcessing = false;
    private bool progressExpanded = true;

    // Schema-related state
    private AnalysisSchema? currentSchema;
    private bool schemaExpanded = false;

    // Analysis state
    private int totalFiles = 0;
    private int processedCount = 0;
    private string? currentFileName;
    private string? authError;
    private DateTime? currentFileStartTime;
    private DateTime? runStartTime;
    private TimeSpan elapsedTime = TimeSpan.Zero;

    private bool CanStartAnalysis => 
        AuthService.IsAuthenticated &&
        (settings.UseBatchProcessing 
            ? !string.IsNullOrEmpty(settings.GoogleAppsScriptBatchUrl) 
            : !string.IsNullOrEmpty(settings.GoogleAppsScriptSequentialUrl)) &&
        !string.IsNullOrEmpty(settings.GeminiApiKey) &&
        !string.IsNullOrEmpty(settings.DriveFolderId) &&
        currentSchema != null;

    /// <summary>
    /// Initializes state for starting a new analysis run.
    /// </summary>
    private void InitializeAnalysisRun()
    {
        authError = null;
        isProcessing = true;
        runStartTime = DateTime.UtcNow;
        elapsedTime = TimeSpan.Zero;
    }

    /// <summary>
    /// Resets state for a fresh analysis (non-retry mode).
    /// </summary>
    /// <param name="statusMessage">Initial status message to display.</param>
    private void ResetForFreshAnalysis(string statusMessage)
    {
        results.Clear();
        errors.Clear();
        fileProgressList.Clear();
        processedCount = 0;
        totalFiles = 0;
        currentFileName = statusMessage;
    }

    /// <summary>
    /// Resets state for retry mode, preserving results but clearing errors.
    /// </summary>
    /// <param name="statusMessage">Initial status message to display.</param>
    private void ResetForRetry(string statusMessage)
    {
        errors.Clear();
        fileProgressList.Clear();
        currentFileName = statusMessage;
    }

    /// <summary>
    /// Extracts retryable files from the current errors list.
    /// Excludes files that failed due to size limits.
    /// </summary>
    /// <returns>List of files that can be retried.</returns>
    private List<DriveFile> GetRetryableFiles()
    {
        return errors
            .Where(e => !e.Error.Contains("exceeds maximum file size", StringComparison.OrdinalIgnoreCase))
            .Select(e => new DriveFile
            {
                Id = e.FileId,
                Name = e.FileName,
                Size = "0" // Size unknown for retry
            }).ToList();
    }

    /// <summary>
    /// Finalizes the analysis run state.
    /// </summary>
    private void FinalizeAnalysisRun()
    {
        isProcessing = false;
        currentFileName = null;
    }

    /// <summary>
    /// Filters files by size limit, adding errors for oversized files.
    /// </summary>
    /// <param name="files">The files to filter.</param>
    /// <returns>List of files within the size limit.</returns>
    private List<DriveFile> FilterFilesBySize(List<DriveFile> files)
    {
        var validFiles = new List<DriveFile>();
        
        foreach (var file in files)
        {
            if (long.TryParse(file.Size, out var fileSizeBytes) && fileSizeBytes > MaxFileSizeBytes)
            {
                var fileSizeMB = Math.Round(fileSizeBytes / (1024.0 * 1024.0), 1);
                errors.Add(new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = $"File size ({fileSizeMB} MB) exceeds maximum file size limit of 50 MB",
                    OccurredAt = DateTime.UtcNow
                });
            }
            else
            {
                validFiles.Add(file);
            }
        }
        
        return validFiles;
    }

    // Note: OnInitializedAsync is not called when the component is reused in the same session,
    // e.g., when navigating back to this page. Manual initialization logic should be placed in
    // a separate method and called from OnParametersSetAsync or similar lifecycle method
    protected override async Task OnInitializedAsync()
    {
        AuthService.OnAuthStateChanged += OnAuthStateChanged;
        
        // Load settings from localStorage
        var storedSettings = await LocalStorage.GetItemAsync<AppSettings>("app_settings");
        if (storedSettings != null)
        {
            settings = storedSettings;
            settingsExpanded = false; // Collapse if settings already exist
        }

        // Load schema from localStorage only
        currentSchema = await SchemaStorage.LoadSchemaAsync();
        if (currentSchema == null)
        {
            schemaExpanded = true;
        }

        // Initialize Google Auth if client ID exists
        if (!string.IsNullOrEmpty(settings.GoogleClientId))
        {
            await AuthService.InitializeAsync(settings.GoogleClientId);
            
            // Try to restore session from localStorage
            await AuthService.TryRestoreSessionAsync();
        }
    }

    private void OnAuthStateChanged(GoogleAuthToken? token)
    {
        InvokeAsync(StateHasChanged);
    }

    private async Task SignIn()
    {
        if (string.IsNullOrEmpty(settings.GoogleClientId))
        {
            authError = "Please enter your Google Client ID first";
            return;
        }

        authError = null;
        isSigningIn = true;
        StateHasChanged();

        try
        {
            await AuthService.InitializeAsync(settings.GoogleClientId);
            var token = await AuthService.SignInAsync();
            
            if (token == null)
            {
                authError = "Sign in was cancelled or failed";
            }
        }
        catch (Exception ex)
        {
            authError = $"Sign in failed: {ex.Message}";
        }
        finally
        {
            isSigningIn = false;
            StateHasChanged();
        }
    }

    private async Task SignOut()
    {
        await AuthService.SignOutAsync();
    }

    private async Task StartAnalysis(bool isRetry = false)
    {
        if (!CanStartAnalysis) return;

        // Route to batch or sequential processing based on settings
        if (settings.UseBatchProcessing)
        {
            await StartBatchAnalysis(isRetry);
            return;
        }

        InitializeAnalysisRun();
        
        List<DriveFile> files;
        
        if (isRetry)
        {
            files = GetRetryableFiles();
            ResetForRetry("Retrying failed files...");
        }
        else
        {
            files = new List<DriveFile>();
            ResetForFreshAnalysis("Fetching file list...");
        }
        
        StateHasChanged();

        try
        {
            if (!isRetry)
            {
                // Check if specific file names are provided
                var specificNames = settings.SpecificFileNames?
                    .Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(name => name.Trim())
                    .Where(name => !string.IsNullOrEmpty(name))
                    .ToList();

                if (specificNames?.Count > 0)
                {
                    // Fetch specific files by name from the folder
                    files = await DriveService.GetFilesByNamesInFolderAsync(settings.DriveFolderId, specificNames, AuthService.CurrentToken!.AccessToken);
                }
                else
                {
                    // Get list of PDF files from Drive folder
                    files = await DriveService.ListPdfFilesInFolderAsync(
                        settings.DriveFolderId,
                        AuthService.CurrentToken!.AccessToken,
                        settings.MaxFilesToProcess,
                        settings.SkipFiles);
                }

                totalFiles = files.Count;
            }
            // For retry mode, files is already set and totalFiles stays as original
            
            if (files.Count == 0)
            {
                authError = isRetry ? "No failed files to retry" : "No PDF files found in the specified folder";
                isProcessing = false;
                StateHasChanged();
                return;
            }

            StateHasChanged();

            // Generate prompt from current schema
            var prompt = currentSchema != null 
                ? PromptGenerator.GeneratePrompt(currentSchema) 
                : throw new InvalidOperationException("No analysis schema loaded");

            runStartTime = DateTime.UtcNow;

            // Process each file
            foreach (var file in files)
            {
                currentFileName = file.Name;
                currentFileStartTime = DateTime.UtcNow;
                
                // Add file to progress list as "processing"
                fileProgressList.Add(new FileProgress(file.Name, null, false, true));
                StateHasChanged();

                // Check file size before processing
                if (long.TryParse(file.Size, out var fileSizeBytes) && fileSizeBytes > MaxFileSizeBytes)
                {
                    var fileSizeMB = Math.Round(fileSizeBytes / (1024.0 * 1024.0), 1);
                    var error = new DocumentError
                    {
                        FileId = file.Id,
                        FileName = file.Name,
                        Error = $"File size ({fileSizeMB} MB) exceeds maximum file size limit of 50 MB",
                        OccurredAt = DateTime.UtcNow
                    };
                    errors.Add(error);

                    var checkDuration = DateTime.UtcNow - currentFileStartTime.Value;
                    
                    // Update elapsed time since run started
                    elapsedTime = DateTime.UtcNow - runStartTime!.Value;
                    
                    // Update the file progress entry as failed
                    var index = fileProgressList.FindIndex(f => f.FileName == file.Name && f.IsProcessing);
                    if (index >= 0)
                    {
                        fileProgressList[index] = new FileProgress(file.Name, checkDuration, false, false);
                    }

                    StateHasChanged();
                    continue; // Skip to next file
                }

                var (result, analysisError) = await AnalyzerService.AnalyzeDocumentAsync(
                    file,
                    AuthService.CurrentToken!.AccessToken,
                    settings.GeminiApiKey,
                    settings.GeminiModel,
                    settings.GoogleAppsScriptSequentialUrl,
                    prompt);

                var duration = DateTime.UtcNow - currentFileStartTime.Value;
                
                // Update elapsed time since run started
                elapsedTime = DateTime.UtcNow - runStartTime!.Value;
                
                // Update the file progress entry
                var progressIndex = fileProgressList.FindIndex(f => f.FileName == file.Name && f.IsProcessing);
                if (progressIndex >= 0)
                {
                    fileProgressList[progressIndex] = new FileProgress(file.Name, duration, result != null, false);
                }

                if (result != null)
                {
                    // Calculate file size in MB (one decimal place) from the DriveFile.Size (bytes as string)
                    if (long.TryParse(file.Size, out var bytes))
                    {
                        result.FileSizeMB = Math.Round(bytes / (1024.0 * 1024.0), 1);
                    }
                    
                    // Store the analysis duration in whole seconds
                    result.AnalysisDurationSeconds = (int)Math.Round(duration.TotalSeconds);
                    
                    results.Add(result);
                    processedCount++;
                }
                else if (analysisError != null)
                {
                    errors.Add(analysisError);
                }

                StateHasChanged();
            }
        }
        catch (Exception ex)
        {
            authError = $"Analysis failed: {ex.Message}";
        }
        finally
        {
            FinalizeAnalysisRun();
            currentFileStartTime = null;
            StateHasChanged();
        }
    }

    private void HandleImportCompleted(ResultsDisplayComponent.ImportResultsEventArgs args)
    {
        // Clear existing results and load imported data
        results.Clear();
        errors.Clear();
        fileProgressList.Clear();

        // Add imported data
        results.AddRange(args.ImportedResults);
        errors.AddRange(args.ImportedErrors);

        // Update statistics
        totalFiles = results.Count + errors.Count;
        processedCount = results.Count;
        progressExpanded = false;

        StateHasChanged();
    }

    public void Dispose()
    {
        AuthService.OnAuthStateChanged -= OnAuthStateChanged;
        DisposeBatch();
    }
}
