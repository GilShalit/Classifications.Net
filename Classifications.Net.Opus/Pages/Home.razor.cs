using Classifications.Net.Opus.Models;
using Classifications.Net.Opus.Services;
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
    private HashSet<string> expandedResults = new();
    private List<FileProgress> fileProgressList = new();
    
    private bool settingsExpanded = true;
    private bool settingsSaved = false;
    private bool isSigningIn = false;
    private bool isProcessing = false;
    private ViewMode viewMode = ViewMode.Formatted;
    private bool progressExpanded = true;

    // Schema-related state
    private AnalysisSchema? currentSchema;
    private bool schemaExpanded = false;
    private string? schemaMessage;
    private bool schemaMessageIsError = false;

    // Import results state
    private string? importResultsMessage;
    private bool importResultsMessageIsError = false;

    // API version state
    private string? apiVersion;
    private bool isCheckingApiVersion = false;

    private enum ViewMode { Formatted, RawJson, RawCsv }
    
    private int totalFiles = 0;
    private int processedCount = 0;
    private string? currentFileName;
    private string? authError;
    private DateTime? currentFileStartTime;
    private DateTime? runStartTime;
    private TimeSpan elapsedTime = TimeSpan.Zero;

    private record FileProgress(string FileName, TimeSpan? Duration, bool IsSuccess, bool IsProcessing = false);

    private bool CanStartAnalysis => 
        AuthService.IsAuthenticated &&
        !string.IsNullOrEmpty(settings.GoogleAppsScriptUrl) &&
        !string.IsNullOrEmpty(settings.GeminiApiKey) &&
        !string.IsNullOrEmpty(settings.DriveFolderId) &&
        currentSchema != null;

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
            
            // Check API version in background
            _ = CheckApiVersion();
        }

        // Load schema from localStorage only
        currentSchema = await SchemaStorage.LoadSchemaAsync();
        if (currentSchema == null)
        {
            schemaExpanded = true;
            schemaMessage = "No schema found. Import a schema to begin.";
            schemaMessageIsError = true;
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

    private async Task SaveSettings()
    {
        try
        {
            await LocalStorage.SetItemAsync("app_settings", settings);
            settingsSaved = true;
            
            // Re-initialize auth if client ID changed
            if (!string.IsNullOrEmpty(settings.GoogleClientId))
            {
                await AuthService.InitializeAsync(settings.GoogleClientId);
            }
            
            // Check API version
            _ = CheckApiVersion();
            
            // Hide the saved message after 2 seconds
            _ = Task.Delay(2000).ContinueWith(_ =>
            {
                settingsSaved = false;
                InvokeAsync(StateHasChanged);
            });
        }
        catch (Exception ex)
        {
            authError = $"Failed to save settings: {ex.Message}";
        }
    }

    private void ToggleSettings()
    {
        settingsExpanded = !settingsExpanded;
    }

    private async Task CheckApiVersion()
    {
        if (string.IsNullOrEmpty(settings.GoogleAppsScriptUrl))
        {
            apiVersion = null;
            return;
        }

        isCheckingApiVersion = true;
        StateHasChanged();

        try
        {
            var response = await JS.InvokeAsync<JsonElement>("fetchApiVersion", settings.GoogleAppsScriptUrl);
            
            if (response.TryGetProperty("success", out var success) && success.GetBoolean())
            {
                if (response.TryGetProperty("version", out var version))
                {
                    apiVersion = version.GetString();
                }
            }
            else
            {
                apiVersion = "error";
            }
        }
        catch
        {
            apiVersion = "unavailable";
        }
        finally
        {
            isCheckingApiVersion = false;
            StateHasChanged();
        }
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

    private void ToggleSchemaSettings()
    {
        schemaExpanded = !schemaExpanded;
    }

    private async Task ExportSchema()
    {
        if (currentSchema == null) return;
        
        try
        {
            var json = SchemaStorage.ExportToJson(currentSchema);
            var fileName = $"schema-{currentSchema.Name.ToLower().Replace(" ", "-")}-{DateTime.Now:yyyy-MM-dd}.json";
            
            await JS.InvokeVoidAsync("downloadFile", fileName, json, "application/json");
            
            schemaMessage = "Schema exported successfully!";
            schemaMessageIsError = false;
        }
        catch (InvalidOperationException ex)
        {
            schemaMessage = ex.Message;
            schemaMessageIsError = true;
        }
        catch (Exception ex)
        {
            schemaMessage = $"Export failed: {ex.Message}";
            schemaMessageIsError = true;
        }
        ClearSchemaMessageAfterDelay();
    }

    private async Task ImportSchema(InputFileChangeEventArgs e)
    {
        try
        {
            var file = e.File;
            if (file == null) return;

            using var stream = file.OpenReadStream();
            using var reader = new System.IO.StreamReader(stream);
            var json = await reader.ReadToEndAsync();

            var importedSchema = SchemaStorage.ImportFromJson(json);
            if (importedSchema == null)
            {
                schemaMessage = "Failed to parse schema file. Please ensure it's valid JSON.";
                schemaMessageIsError = true;
                ClearSchemaMessageAfterDelay();
                return;
            }

            currentSchema = importedSchema;
            await SchemaStorage.SaveSchemaAsync(currentSchema);
            schemaExpanded = false;
            
            schemaMessage = $"Schema '{currentSchema.Name}' imported successfully!";
            schemaMessageIsError = false;
            ClearSchemaMessageAfterDelay();
        }
        catch (Exception ex)
        {
            schemaMessage = $"Error importing schema: {ex.Message}";
            schemaMessageIsError = true;
            ClearSchemaMessageAfterDelay();
        }
    }

    private void ClearSchemaMessageAfterDelay()
    {
        _ = Task.Delay(3000).ContinueWith(_ =>
        {
            schemaMessage = null;
            InvokeAsync(StateHasChanged);
        });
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

        authError = null;
        isProcessing = true;
        runStartTime = DateTime.UtcNow;
        elapsedTime = TimeSpan.Zero;
        
        List<DriveFile> files = new();
        
        if (isRetry)
        {
            // Retry mode: process only previously failed files (excluding file size errors)
            // Capture the failed files before clearing errors, but skip files that failed due to size
            files = errors
                .Where(e => !e.Error.Contains("exceeds maximum file size", StringComparison.OrdinalIgnoreCase))
                .Select(e => new DriveFile 
                { 
                    Id = e.FileId, 
                    Name = e.FileName,
                    Size = "0" // Size unknown for retry, will be skipped in display
                }).ToList();
            
            // Clear errors and progress but preserve results
            errors.Clear();
            fileProgressList.Clear();
            currentFileName = "Retrying failed files...";
        }
        else
        {
            // Normal mode: clear everything and fetch fresh
            results.Clear();
            errors.Clear();
            fileProgressList.Clear();
            processedCount = 0;
            totalFiles = 0;
            currentFileName = "Fetching file list...";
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
                    settings.GoogleAppsScriptUrl,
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
            isProcessing = false;
            currentFileName = null;
            currentFileStartTime = null;
            StateHasChanged();
        }
    }

    private void ToggleResult(string fileId)
    {
        if (expandedResults.Contains(fileId))
            expandedResults.Remove(fileId);
        else
            expandedResults.Add(fileId);
    }

    private string GetFormattedExportJson()
    {
        var export = new AnalysisResultsExport
        {
            FolderId = settings.DriveFolderId,
            ProcessedAt = DateTime.UtcNow,
            Documents = results,
            Errors = errors
        };

        return JsonSerializer.Serialize(export, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    private async Task<string> GenerateExportFileNameAsync(string extension)
    {
        try
        {
            if (!AuthService.IsAuthenticated || string.IsNullOrEmpty(settings.DriveFolderId))
            {
                return $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}";
            }

            var pathParts = await DriveService.BuildFolderPathAsync(
                settings.DriveFolderId,
                settings.RootFolderId,
                AuthService.CurrentToken!.AccessToken);

            var pathString = pathParts.Count > 0 
                ? string.Join(" - ", pathParts)
                : "export";

            return $"{pathString} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}";
        }
        catch
        {
            // Fallback if folder info can't be retrieved
            return $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}";
        }
    }

    private async Task DownloadResultsJson()
    {
        try
        {
            var json = GetFormattedExportJson();
            var fileName = await GenerateExportFileNameAsync("json");
            
            await JS.InvokeVoidAsync("downloadFile", fileName, json, "application/json");
        }
        catch (Exception ex)
        {
            authError = $"Download failed: {ex.Message}";
        }
    }

    private async Task DownloadResultsCsv()
    {
        try
        {
            var csv = AddUtf8Bom(GenerateCsv());
            var fileName = await GenerateExportFileNameAsync("csv");
            
            await JS.InvokeVoidAsync("downloadFile", fileName, csv, "text/csv");
        }
        catch (Exception ex)
        {
            authError = $"Download failed: {ex.Message}";
        }
    }

    private async Task DownloadErrorsCsv()
    {
        try
        {
            var csv = AddUtf8Bom(GenerateErrorsCsv());
            var fileName = await GenerateExportFileNameAsync("errors.csv");
            
            await JS.InvokeVoidAsync("downloadFile", fileName, csv, "text/csv");
        }
        catch (Exception ex)
        {
            authError = $"Download failed: {ex.Message}";
        }
    }

    private string GenerateErrorsCsv()
    {
        if (errors.Count == 0) return "";
        
        var sb = new System.Text.StringBuilder();
        
        // Header row
        var headers = new List<string> { "FileName", "FileUrl", "Error", "OccurredAt" };
        sb.AppendLine(string.Join(",", headers.Select(h => EscapeCsvField(h))));
        
        // Data rows
        foreach (var error in errors)
        {
            var row = new List<string>
            {
                EscapeCsvField(error.FileName),
                EscapeCsvField(GetFileUrl(error.FileId)),
                EscapeCsvField(error.Error),
                EscapeCsvField(error.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss"))
            };
            sb.AppendLine(string.Join(",", row));
        }
        
        return sb.ToString();
    }

    private async Task ImportResults(InputFileChangeEventArgs e)
    {
        try
        {
            var file = e.File;
            if (file == null) return;

            using var stream = file.OpenReadStream(maxAllowedSize: 10 * 1024 * 1024); // 10MB limit
            using var reader = new System.IO.StreamReader(stream);
            var json = await reader.ReadToEndAsync();

            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };

            var importedData = JsonSerializer.Deserialize<AnalysisResultsExport>(json, options);
            
            if (importedData == null)
            {
                importResultsMessage = "Invalid results file";
                importResultsMessageIsError = true;
                ClearImportResultsMessageAfterDelay();
                return;
            }

            // Clear existing results and load imported data
            results.Clear();
            errors.Clear();
            expandedResults.Clear();
            fileProgressList.Clear();

            // Re-parse Analysis from RawJson for each document
            foreach (var doc in importedData.Documents)
            {
                if (!string.IsNullOrEmpty(doc.RawJson) && doc.Analysis == null)
                {
                    doc.Analysis = DynamicAnalysis.Parse(doc.RawJson);
                }
                results.Add(doc);
            }

            foreach (var error in importedData.Errors)
            {
                errors.Add(error);
            }

            // Update statistics
            totalFiles = results.Count + errors.Count;
            processedCount = results.Count;
            progressExpanded = false;

            importResultsMessage = $"Loaded {results.Count} documents";
            importResultsMessageIsError = false;
            ClearImportResultsMessageAfterDelay();
        }
        catch (Exception ex)
        {
            importResultsMessage = $"Import failed: {ex.Message}";
            importResultsMessageIsError = true;
            ClearImportResultsMessageAfterDelay();
        }
    }

    private void ClearImportResultsMessageAfterDelay()
    {
        _ = Task.Delay(4000).ContinueWith(_ =>
        {
            importResultsMessage = null;
            InvokeAsync(StateHasChanged);
        });
    }

    private static string GetFileUrl(string fileId) => $"https://drive.google.com/file/d/{fileId}/view";

    // Prefix UTF-8 BOM so Excel opens CSV as Unicode
    private static string AddUtf8Bom(string csv) => "\uFEFF" + (csv ?? string.Empty);

    private string GenerateCsv()
    {
        if (currentSchema == null || results.Count == 0) return "";
        
        var sb = new System.Text.StringBuilder();
        
        // Build header from schema fields
        var headers = new List<string> { "FileName", "FileUrl" };
        foreach (var field in currentSchema.Fields)
        {
            headers.Add(field.DisplayName);
        }
        headers.Add("ProcessedAt");
        headers.Add("FileSizeMB");
        headers.Add("AnalysisDurationSeconds");
        sb.AppendLine(string.Join(",", headers.Select(h => EscapeCsvField(h))));
        
        // Build rows
        foreach (var result in results)
        {
            if (result.Analysis == null) continue;
            
            var row = new List<string>
            {
                EscapeCsvField(result.FileName),
                EscapeCsvField(GetFileUrl(result.FileId))
            };
            
            foreach (var field in currentSchema.Fields)
            {
                var value = GetFieldValueForCsv(result.Analysis, field);
                row.Add(EscapeCsvField(value));
            }
            
            row.Add(EscapeCsvField(result.ProcessedAt.ToString("yyyy-MM-dd HH:mm:ss")));
            row.Add(EscapeCsvField(result.FileSizeMB.ToString("F1")));
            row.Add(EscapeCsvField(result.AnalysisDurationSeconds.ToString()));
            sb.AppendLine(string.Join(",", row));
        }
        
        return sb.ToString();
    }

    private string GetFieldValueForCsv(DynamicAnalysis analysis, SchemaField field)
    {
        var rawValue = analysis.GetRawField(field.Name);
        if (rawValue == null) return "";
        
        return field.Type switch
        {
            FieldType.String => rawValue.Value.ValueKind == JsonValueKind.String 
                ? rawValue.Value.GetString() ?? "" 
                : rawValue.Value.ToString(),
            FieldType.StringArray => string.Join("|", 
                rawValue.Value.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString())
                    .Where(s => !string.IsNullOrEmpty(s))),
            FieldType.Object => FlattenObjectForCsv(rawValue.Value, field.ChildFields),
            FieldType.ObjectArray => FlattenObjectArrayForCsv(rawValue.Value, field.ChildFields),
            _ => ""
        };
    }

    private string FlattenObjectForCsv(JsonElement element, List<SchemaField>? childFields, int depth = 0)
    {
        if (element.ValueKind != JsonValueKind.Object) return "";
        
        // Delimiter hierarchy: depth 0 = $ (between second-level properties like hebrew/english)
        //                      depth 1+ = # (between third-level properties like surname/givenNames)
        var delimiter = depth == 0 ? "$" : "#";
        
        var parts = new List<string>();
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                var val = prop.Value.GetString();
                if (!string.IsNullOrEmpty(val))
                    parts.Add(val);
            }
            else if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                var nested = FlattenObjectForCsv(prop.Value, null, depth + 1);
                if (!string.IsNullOrEmpty(nested))
                    parts.Add(nested);
            }
        }
        return string.Join(delimiter, parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    private string FlattenObjectArrayForCsv(JsonElement element, List<SchemaField>? childFields)
    {
        if (element.ValueKind != JsonValueKind.Array) return "";
        
        var items = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            items.Add(FlattenObjectForCsv(item, childFields, 0)); // Start at depth 0 for each array item
        }
        return string.Join("|", items.Where(i => !string.IsNullOrEmpty(i)));
    }

    private static string EscapeCsvField(string field)
    {
        if (string.IsNullOrEmpty(field)) return "\"\"";
        
        // If field contains comma, quote, newline, or pipe - wrap in quotes and escape quotes
        if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
        {
            return $"\"{field.Replace("\"", "\"\"")}\"";
        }
        return $"\"{field}\"";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}m {duration.Seconds}s";
        }
        return $"{(int)Math.Round(duration.TotalSeconds)}s";
    }

    private static string FormatElapsedTime(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
        {
            return $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        }
        return $"0:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
    }

    private string GetEstimatedCompletion()
    {
        var completedCount = processedCount + errors.Count;
        if (completedCount == 0 || totalFiles == 0 || elapsedTime.TotalSeconds < 1)
        {
            return "--:--";
        }
        
        var percentComplete = (double)completedCount / totalFiles;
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

    public void Dispose()
    {
        AuthService.OnAuthStateChanged -= OnAuthStateChanged;
        DisposeBatch();
    }
}
