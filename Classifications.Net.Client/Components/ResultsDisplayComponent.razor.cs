using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace Classifications.Net.Client.Components;

public partial class ResultsDisplayComponent
{
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IGoogleDriveService DriveService { get; set; } = default!;
    [Inject] private IGoogleAuthService AuthService { get; set; } = default!;
    [Inject] private ICsvExportService CsvExportService { get; set; } = default!;

    // Parameters
    [Parameter, EditorRequired]
    public List<DocumentResult> Results { get; set; } = new();

    [Parameter, EditorRequired]
    public List<DocumentError> Errors { get; set; } = new();

    [Parameter]
    public AnalysisSchema? CurrentSchema { get; set; }

    [Parameter]
    public string? DriveFolderPath { get; set; }

    [Parameter]
    public string? RootFolderPath { get; set; }

    [Parameter]
    public bool UseSampling { get; set; }

    // Event callback for import completion - parent needs to update its statistics
    [Parameter]
    public EventCallback<ImportResultsEventArgs> OnImportCompleted { get; set; }

    // Internal state
    private HashSet<string> ExpandedResults { get; set; } = new();
    private ViewModeEnum ViewMode { get; set; } = ViewModeEnum.Formatted;
    private string? importResultsMessage;
    private bool importResultsMessageIsError = false;

    public enum ViewModeEnum
    {
        Formatted,
        RawJson,
        RawCsv
    }

    public class ImportResultsEventArgs
    {
        public List<DocumentResult> ImportedResults { get; set; } = new();
        public List<DocumentError> ImportedErrors { get; set; } = new();
    }

    private void OnViewModeChanged(ViewModeEnum newMode)
    {
        ViewMode = newMode;
    }

    private void ToggleResult(string fileId)
    {
        if (ExpandedResults.Contains(fileId))
            ExpandedResults.Remove(fileId);
        else
            ExpandedResults.Add(fileId);
    }

    private static string GetFileUrl(string fileId) => $"https://drive.google.com/file/d/{fileId}/view";

    private string GetFormattedExportJson()
    {
        var export = new AnalysisResultsExport
        {
            FolderPath = DriveFolderPath ?? string.Empty,
            ProcessedAt = DateTime.UtcNow,
            Documents = Results,
            Errors = Errors
        };

        return JsonSerializer.Serialize(export, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new Classifications.Net.Shared.Models.UnescapedJsonElementConverter() }
        });
    }

    private string GenerateCsv()
    {
        if (CurrentSchema == null || Results.Count == 0) return "";
        return CsvExportService.GenerateResultsCsv(CurrentSchema, Results);
    }

    private Task<string> GenerateExportFileNameAsync(string extension)
    {
        try
        {
            if (UseSampling)
            {
                var samplingPrefix = "Sampling";
                if (!string.IsNullOrEmpty(RootFolderPath))
                {
                    var rootName = RootFolderPath.TrimEnd('/');
                    var lastSlash = rootName.LastIndexOf('/');
                    if (lastSlash >= 0)
                        rootName = rootName[(lastSlash + 1)..];

                    if (!string.IsNullOrEmpty(rootName))
                        samplingPrefix = $"{rootName} - Sampling";
                }
                return Task.FromResult($"{samplingPrefix} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}");
            }

            if (string.IsNullOrEmpty(DriveFolderPath))
            {
                return Task.FromResult($"{DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}");
            }

            // Derive export name from the folder path directly
            // Use the path relative to root if RootFolderPath is set, otherwise use analysis path
            var effectivePath = DriveFolderPath;
            if (!string.IsNullOrEmpty(RootFolderPath) && DriveFolderPath.StartsWith(RootFolderPath, StringComparison.OrdinalIgnoreCase))
            {
                // Use the portion from root folder onwards
                effectivePath = DriveFolderPath;
            }

            // Strip "My Drive/" or "Shared with me/" prefix for cleaner names
            var pathForName = effectivePath;
            if (pathForName.StartsWith("My Drive/", StringComparison.OrdinalIgnoreCase))
                pathForName = pathForName["My Drive/".Length..];
            else if (pathForName.StartsWith("Shared with me/", StringComparison.OrdinalIgnoreCase))
                pathForName = pathForName["Shared with me/".Length..];

            var pathString = !string.IsNullOrEmpty(pathForName)
                ? pathForName.Replace("/", " - ")
                : "export";

            return Task.FromResult($"{pathString} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}");
        }
        catch
        {
            return Task.FromResult($"{DateTime.Now:yyyy-MM-dd HH-mm-ss}.{extension}");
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
            importResultsMessage = $"Download failed: {ex.Message}";
            importResultsMessageIsError = true;
            ClearImportResultsMessageAfterDelay();
        }
    }

    private async Task DownloadResultsCsv()
    {
        try
        {
            if (CurrentSchema == null) return;
            var csv = CsvExportService.AddUtf8Bom(CsvExportService.GenerateResultsCsv(CurrentSchema, Results));
            var fileName = await GenerateExportFileNameAsync("csv");
            
            await JS.InvokeVoidAsync("downloadFile", fileName, csv, "text/csv");
        }
        catch (Exception ex)
        {
            importResultsMessage = $"Download failed: {ex.Message}";
            importResultsMessageIsError = true;
            ClearImportResultsMessageAfterDelay();
        }
    }

    private async Task DownloadErrorsCsv()
    {
        try
        {
            var csv = CsvExportService.AddUtf8Bom(CsvExportService.GenerateErrorsCsv(Errors));
            var fileName = await GenerateExportFileNameAsync("errors.csv");
            
            await JS.InvokeVoidAsync("downloadFile", fileName, csv, "text/csv");
        }
        catch (Exception ex)
        {
            importResultsMessage = $"Download failed: {ex.Message}";
            importResultsMessageIsError = true;
            ClearImportResultsMessageAfterDelay();
        }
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

            // Re-parse Analysis from RawJson for each document
            foreach (var doc in importedData.Documents)
            {
                if (!string.IsNullOrEmpty(doc.RawJson) && doc.Analysis == null)
                {
                    doc.Analysis = DynamicAnalysis.Parse(doc.RawJson);
                }
            }

            importResultsMessage = $"Loaded {importedData.Documents.Count} documents";
            importResultsMessageIsError = false;
            ClearImportResultsMessageAfterDelay();

            // Notify parent to update its collections and statistics
            await OnImportCompleted.InvokeAsync(new ImportResultsEventArgs
            {
                ImportedResults = importedData.Documents,
                ImportedErrors = importedData.Errors
            });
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
}
