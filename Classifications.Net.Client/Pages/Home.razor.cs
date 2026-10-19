using Classifications.Net.Client.Helpers;
using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using Classifications.Net.Client.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using System.Text.Json;
using SharedModels = Classifications.Net.Shared.Models;

namespace Classifications.Net.Client.Pages;

public partial class Home : IDisposable
{
    [Inject] private IGoogleAuthService AuthService { get; set; } = default!;
    [Inject] private IGoogleDriveService DriveService { get; set; } = default!;
    [Inject] private IAzureDocumentAnalyzerService AzureAnalyzerService { get; set; } = default!;
    [Inject] private IAzureBatchAnalyzerService AzureBatchService { get; set; } = default!;
    [Inject] private ILocalStorageService LocalStorage { get; set; } = default!;
    [Inject] private ISchemaStorageService SchemaStorage { get; set; } = default!;
    [Inject] private IPromptGeneratorService PromptGenerator { get; set; } = default!;
    [Inject] private ICsvExportService CsvExportService { get; set; } = default!;
    [Inject] private IPostProcessingService PostProcessingService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    // App version from helper
    private static string AppVersion => AppVersionHelper.Version;

    // Refresh the Google token when less than this remains before expiry
    private static readonly TimeSpan TokenRefreshMargin = TimeSpan.FromMinutes(10);
    private const string SessionExpiredMessage = "Google session expired and could not be refreshed. Sign in again to continue.";

    private AppSettings settings = new();
    private List<DocumentResult> results = new();
    private List<DocumentError> errors = new();
    private List<FileProgress> fileProgressList = new();

    private bool settingsExpanded = true;
    private bool isSigningIn = false;
    private bool isProcessing = false;
    private bool progressExpanded = true;
    private CancellationTokenSource? _sequentialCts;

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
        IsBackendConfigured() &&
        !string.IsNullOrEmpty(settings.GeminiApiKey) &&
        (settings.UseSampling
            ? !string.IsNullOrEmpty(settings.RootFolderPath)
            : !string.IsNullOrEmpty(folderPathOverride ?? settings.DriveFolderPath)) &&
        currentSchema != null;

    /// <summary>
    /// Checks if the Azure Functions backend is properly configured.
    /// </summary>
    private bool IsBackendConfigured()
    {
        return !string.IsNullOrEmpty(settings.AzureFunctionBaseUrl);
    }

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
    private void ResetForFreshAnalysis(string statusMessage)
    {
        results.Clear();
        errors.Clear();
        fileProgressList.Clear();
        processedCount = 0;
        totalFiles = 0;
        missingBatchFiles = null;
        currentFileName = statusMessage;
    }

    /// <summary>
    /// Resets state for retry mode, preserving results but clearing errors.
    /// </summary>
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
    private List<DriveFile> GetRetryableFiles()
    {
        return errors
            .Where(e => !e.Error.Contains("exceeds maximum file size", StringComparison.OrdinalIgnoreCase))
            .Select(e => new DriveFile
            {
                Id = e.FileId,
                Name = e.FileName,
                Size = "0"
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
    /// Auto-saves JSON, CSV, and error files to the user-selected local directory
    /// if a local save folder has been configured.
    /// Returns true if files were saved, false otherwise.
    /// </summary>
    private async Task<bool> AutoSaveResultsAsync()
    {
        if (results.Count == 0 && errors.Count == 0) return false;

        try
        {
            var hasDir = await JS.InvokeAsync<bool>("hasLocalSaveDirectory");
            if (!hasDir) return false;

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
            var nameBase = GenerateExportFileNameBase();

            // Save JSON
            if (results.Count > 0)
            {
                var export = new AnalysisResultsExport
                {
                    FolderPath = folderPathOverride ?? settings.DriveFolderPath ?? string.Empty,
                    ProcessedAt = DateTime.UtcNow,
                    Documents = results,
                    Errors = errors
                };
                var json = JsonSerializer.Serialize(export, JsonExportOptions.Default);
                await JS.InvokeAsync<bool>("saveFileToLocalDirectory", $"{nameBase} {timestamp}.json", json);
            }

            // Save CSV
            if (results.Count > 0 && currentSchema != null)
            {
                var csv = CsvExportService.AddUtf8Bom(CsvExportService.GenerateResultsCsv(currentSchema, results));
                await JS.InvokeAsync<bool>("saveFileToLocalDirectory", $"{nameBase} {timestamp}.csv", csv);
            }

            // Save errors CSV
            if (errors.Count > 0)
            {
                var errorsCsv = CsvExportService.AddUtf8Bom(CsvExportService.GenerateErrorsCsv(errors));
                await JS.InvokeAsync<bool>("saveFileToLocalDirectory", $"{nameBase} {timestamp}.errors.csv", errorsCsv);
            }

            Console.WriteLine($"[AutoSave] Saved results to local folder: {settings.LocalSavePath}");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AutoSave] Warning: Failed to auto-save results: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Generates the base file name for exports (without timestamp or extension).
    /// Mirrors the naming logic in ResultsDisplayComponent.GenerateExportFileNameAsync.
    /// </summary>
    private string GenerateExportFileNameBase()
    {
        try
        {
            if (settings.UseSampling)
            {
                var samplingPrefix = "Sampling";
                if (!string.IsNullOrEmpty(settings.RootFolderPath))
                {
                    var rootName = settings.RootFolderPath.TrimEnd('/');
                    var lastSlash = rootName.LastIndexOf('/');
                    if (lastSlash >= 0) rootName = rootName[(lastSlash + 1)..];
                    if (!string.IsNullOrEmpty(rootName)) samplingPrefix = $"{rootName} - Sampling";
                }
                return samplingPrefix;
            }

            var pathForName = folderPathOverride ?? settings.DriveFolderPath;
            if (string.IsNullOrEmpty(pathForName))
                return "export";

            if (pathForName.StartsWith("My Drive/", StringComparison.OrdinalIgnoreCase))
                pathForName = pathForName["My Drive/".Length..];
            else if (pathForName.StartsWith("Shared with me/", StringComparison.OrdinalIgnoreCase))
                pathForName = pathForName["Shared with me/".Length..];

            return !string.IsNullOrEmpty(pathForName)
                ? pathForName.Replace("/", " - ")
                : "export";
        }
        catch
        {
            return "export";
        }
    }

    /// <summary>
    /// Filters files by size limit, adding errors for oversized files.
    /// </summary>
    private List<DriveFile> FilterFilesBySize(List<DriveFile> files)
    {
        var result = FileSizeValidator.ValidateFileSizes(files);
        errors.AddRange(result.Errors);
        return result.ValidFiles;
    }

    protected override async Task OnInitializedAsync()
    {
        AuthService.OnAuthStateChanged += OnAuthStateChanged;

        // Load settings from localStorage
        var storedSettings = await LocalStorage.GetItemAsync<AppSettings>("app_settings");
        if (storedSettings != null)
        {
            settings = storedSettings;
            settingsExpanded = false;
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

    /// <summary>
    /// Returns the analysis folder path. A path not starting with "My Drive" or "Shared with me"
    /// is treated as relative to <see cref="AppSettings.RootFolderPath"/>.
    /// </summary>
    private string GetAnalysisFolderPath()
    {
        if (folderPathOverride != null) return folderPathOverride;
        var path = settings.DriveFolderPath?.Trim() ?? string.Empty;
        if (path.StartsWith("My Drive", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("Shared with me", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(settings.RootFolderPath))
        {
            return path;
        }
        return $"{settings.RootFolderPath.Trim().TrimEnd('/')}/{path.TrimStart('/')}";
    }

    /// <summary>
    /// Resolves a Google Drive folder path to a folder ID.
    /// Returns null and sets authError if resolution fails.
    /// </summary>
    private async Task<string?> ResolveDriveFolderIdAsync(string folderPath, string fieldName)
    {
        try
        {
            if (!await AuthService.EnsureValidTokenAsync(TokenRefreshMargin))
            {
                authError = SessionExpiredMessage;
                return null;
            }

            var folderId = await DriveService.ResolveFolderPathAsync(folderPath, AuthService.CurrentToken!.AccessToken);
            if (folderId == null)
            {
                authError = $"Could not find folder: {folderPath}";
            }
            return folderId;
        }
        catch (ArgumentException ex)
        {
            authError = $"Invalid {fieldName}: {ex.Message}";
            return null;
        }
        catch (Exception ex)
        {
            authError = $"Failed to resolve {fieldName}: {ex.Message}";
            return null;
        }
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
                // Resolve folder path to ID
                currentFileName = "Resolving folder path...";
                StateHasChanged();

                var folderPath = settings.UseSampling ? settings.RootFolderPath : GetAnalysisFolderPath();
                var folderId = await ResolveDriveFolderIdAsync(folderPath, "Drive folder path");
                if (folderId == null)
                {
                    isProcessing = false;
                    StateHasChanged();
                    return;
                }

                currentFileName = "Fetching file list...";
                StateHasChanged();

                var specificNames = settings.SpecificFileNames?
                    .Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(name => name.Trim())
                    .Where(name => !string.IsNullOrEmpty(name))
                    .ToList();

                if (specificNames?.Count > 0)
                {
                    files = await DriveService.GetFilesByNamesInFolderAsync(folderId, specificNames, AuthService.CurrentToken!.AccessToken);
                }
                else if (settings.UseSampling)
                {
                    files = await DriveService.ListSampledFilesAsync(
                        folderId,
                        AuthService.CurrentToken!.AccessToken);
                }
                else
                {
                    files = await DriveService.ListPdfFilesInFolderAsync(
                        folderId,
                        AuthService.CurrentToken!.AccessToken,
                        settings.MaxFilesToProcess > 0 ? settings.MaxFilesToProcess : null,
                        settings.SkipFiles);
                }

                totalFiles = files.Count;
            }

            if (files.Count == 0)
            {
                authError = isRetry ? "No failed files to retry" : "No PDF files found in the specified folder";
                isProcessing = false;
                StateHasChanged();
                return;
            }

            StateHasChanged();

            var prompt = currentSchema != null
                ? PromptGenerator.GeneratePrompt(currentSchema)
                : throw new InvalidOperationException("No analysis schema loaded");

            runStartTime = DateTime.UtcNow;

            _sequentialCts = new CancellationTokenSource();
            var cancellationToken = _sequentialCts.Token;

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                currentFileName = file.Name;
                currentFileStartTime = DateTime.UtcNow;

                fileProgressList.Add(new FileProgress(file.Name, null, false, true));
                StateHasChanged();

                if (FileSizeValidator.IsOversized(file, out var fileSizeMB))
                {
                    errors.Add(FileSizeValidator.CreateOversizedError(file, fileSizeMB));

                    var checkDuration = DateTime.UtcNow - currentFileStartTime.Value;
                    elapsedTime = DateTime.UtcNow - runStartTime!.Value;

                    var index = fileProgressList.FindIndex(f => f.FileName == file.Name && f.IsProcessing);
                    if (index >= 0)
                    {
                        fileProgressList[index] = new FileProgress(file.Name, checkDuration, false, false);
                    }

                    StateHasChanged();
                    continue;
                }

                if (!await AuthService.EnsureValidTokenAsync(TokenRefreshMargin))
                {
                    authError = SessionExpiredMessage;
                    break;
                }

                var (result, analysisError) = await AzureAnalyzerService.AnalyzeDocumentAsync(
                    ToSharedDriveFile(file),
                    AuthService.CurrentToken!.AccessToken,
                    settings.GeminiApiKey,
                    settings.GeminiModel,
                    settings.AzureFunctionBaseUrl,
                    prompt,
                    cancellationToken);

                var duration = DateTime.UtcNow - currentFileStartTime.Value;
                elapsedTime = DateTime.UtcNow - runStartTime!.Value;

                var progressIndex = fileProgressList.FindIndex(f => f.FileName == file.Name && f.IsProcessing);
                if (progressIndex >= 0)
                {
                    fileProgressList[progressIndex] = new FileProgress(file.Name, duration, result != null, false);
                }

                if (result != null)
                {
                    if (long.TryParse(file.Size, out var bytes))
                    {
                        result.FileSizeMB = Math.Round(bytes / (1024.0 * 1024.0), 1);
                    }

                    result.AnalysisDurationSeconds = (int)Math.Round(duration.TotalSeconds);
                    result.SubFolder = file.FolderPath;

                    if (currentSchema?.EnablePostProcessing == true && result.Analysis != null)
                    {
                        PostProcessingService.Apply(result.Analysis, currentSchema);
                    }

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
        catch (OperationCanceledException)
        {
            authError = "Sequential processing cancelled";
        }
        catch (Exception ex)
        {
            authError = $"Analysis failed: {ex.Message}";
        }
        finally
        {
            // Mark any in-progress file as stopped (e.g. after cancellation)
            for (int i = 0; i < fileProgressList.Count; i++)
            {
                if (fileProgressList[i].IsProcessing)
                {
                    var elapsed = currentFileStartTime.HasValue
                        ? DateTime.UtcNow - currentFileStartTime.Value
                        : (TimeSpan?)null;
                    fileProgressList[i] = new FileProgress(fileProgressList[i].FileName, elapsed, false, false);
                }
            }

            // Auto-save results to local folder if configured and run produced results
            // (folder range runs save once per folder themselves)
            string? saveMessage = null;
            if (string.IsNullOrEmpty(authError) && results.Count > 0 && !isFolderRangeRunning)
            {
                var saved = await AutoSaveResultsAsync();
                saveMessage = saved
                    ? $"Results saved to {settings.LocalSavePath}"
                    : "Results not saved (no local folder selected)";
            }

            _sequentialCts?.Dispose();
            _sequentialCts = null;
            FinalizeAnalysisRun();
            currentFileStartTime = null;

            if (saveMessage != null)
            {
                currentFileName = saveMessage;
            }

            StateHasChanged();
        }
    }

    private void CancelSequentialRun()
    {
        folderRangeCancelRequested = true;
        _sequentialCts?.Cancel();
    }

    private void HandleImportCompleted(ResultsDisplayComponent.ImportResultsEventArgs args)
    {
        results.Clear();
        errors.Clear();
        fileProgressList.Clear();

        results.AddRange(args.ImportedResults);
        errors.AddRange(args.ImportedErrors);

        totalFiles = results.Count + errors.Count;
        processedCount = results.Count;
        progressExpanded = false;

        StateHasChanged();
    }

    /// <summary>
    /// Converts local DriveFile to shared model DriveFile for Azure services
    /// </summary>
    private static SharedModels.DriveFile ToSharedDriveFile(DriveFile file)
    {
        return new SharedModels.DriveFile
        {
            Id = file.Id,
            Name = file.Name,
            MimeType = file.MimeType,
            Size = file.Size,
            CreatedTime = file.CreatedTime,
            ModifiedTime = file.ModifiedTime
        };
    }

    public void Dispose()
    {
        AuthService.OnAuthStateChanged -= OnAuthStateChanged;
        _sequentialCts?.Dispose();
        DisposeBatch();
    }
}
