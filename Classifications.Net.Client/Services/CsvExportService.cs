using Classifications.Net.Client.Models;
using System.Text;
using System.Text.Json;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Service for generating CSV exports from analysis results
/// </summary>
public interface ICsvExportService
{
    /// <summary>
    /// Generate CSV content from analysis results based on the provided schema
    /// </summary>
    string GenerateResultsCsv(AnalysisSchema schema, IEnumerable<DocumentResult> results);

    /// <summary>
    /// Generate CSV content from document errors
    /// </summary>
    string GenerateErrorsCsv(IEnumerable<DocumentError> errors);

    /// <summary>
    /// Add UTF-8 BOM prefix so Excel opens CSV as Unicode
    /// </summary>
    string AddUtf8Bom(string csv);
}

public class CsvExportService : ICsvExportService
{
    public string GenerateResultsCsv(AnalysisSchema schema, IEnumerable<DocumentResult> results)
    {
        var resultsList = results.ToList();
        if (resultsList.Count == 0) return string.Empty;

        var sb = new StringBuilder();

        // Check if any result has the synthetic coms_title field from post-processing
        var hasComsTitle = resultsList.Any(r =>
            r.Analysis?.Fields != null && r.Analysis.Fields.ContainsKey("coms_title"));

        // Include SubFolder only when some file came from a sub-folder of the analyzed folder
        var hasSubFolder = resultsList.Any(r => !string.IsNullOrEmpty(r.SubFolder));

        // Build header from schema fields
        var headers = new List<string> { "FileName" };
        if (hasSubFolder)
            headers.Add("SubFolder");
        headers.Add("FileUrl");
        if (hasComsTitle)
            headers.Add("ComsTitle");
        foreach (var field in schema.Fields)
        {
            headers.Add(field.DisplayName);
        }
        headers.Add("ProcessedAt");
        headers.Add("FileSizeMB");
        headers.Add("AnalysisDurationSeconds");
        headers.Add("GeminiModel");
        sb.AppendLine(string.Join(",", headers.Select(EscapeCsvField)));

        // Build rows
        foreach (var result in resultsList)
        {
            if (result.Analysis == null) continue;

            var row = new List<string> { EscapeCsvField(result.FileName) };
            if (hasSubFolder)
                row.Add(EscapeCsvField(result.SubFolder));
            row.Add(EscapeCsvField(GetFileUrl(result.FileId)));

            if (hasComsTitle)
            {
                var comsTitleValue = result.Analysis.Fields.TryGetValue("coms_title", out var ct)
                    && ct.ValueKind == JsonValueKind.String
                    ? ct.GetString() ?? string.Empty
                    : string.Empty;
                row.Add(EscapeCsvField(comsTitleValue));
            }

            foreach (var field in schema.Fields)
            {
                var value = GetFieldValueForCsv(result.Analysis, field);
                row.Add(EscapeCsvField(value));
            }

            row.Add(EscapeCsvField(result.ProcessedAt.ToString("yyyy-MM-dd HH:mm:ss")));
            row.Add(EscapeCsvField(result.FileSizeMB.ToString("F1")));
            row.Add(EscapeCsvField(result.AnalysisDurationSeconds.ToString()));
            row.Add(EscapeCsvField(result.GeminiModel));
            sb.AppendLine(string.Join(",", row));
        }

        return sb.ToString();
    }

    public string GenerateErrorsCsv(IEnumerable<DocumentError> errors)
    {
        var errorsList = errors.ToList();
        if (errorsList.Count == 0) return string.Empty;

        var sb = new StringBuilder();

        // Header row
        var headers = new List<string> { "FileName", "FileUrl", "Error", "OccurredAt" };
        sb.AppendLine(string.Join(",", headers.Select(EscapeCsvField)));

        // Data rows
        foreach (var error in errorsList)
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

    public string AddUtf8Bom(string csv) => "\uFEFF" + (csv ?? string.Empty);

    private static string GetFileUrl(string fileId) => $"https://drive.google.com/file/d/{fileId}/view";

    private static string GetFieldValueForCsv(DynamicAnalysis analysis, SchemaField field)
    {
        var rawValue = analysis.GetRawField(field.Name);
        if (rawValue == null) return string.Empty;

        return field.Type switch
        {
            FieldType.String => rawValue.Value.ValueKind == JsonValueKind.String
                ? rawValue.Value.GetString() ?? string.Empty
                : rawValue.Value.ToString(),
            FieldType.StringArray => string.Join("|",
                rawValue.Value.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString())
                    .Where(s => !string.IsNullOrEmpty(s))),
            FieldType.Object => FlattenObjectForCsv(rawValue.Value, field.ChildFields),
            FieldType.ObjectArray => FlattenObjectArrayForCsv(rawValue.Value, field.ChildFields),
            _ => string.Empty
        };
    }

    private static string FlattenObjectForCsv(JsonElement element, List<SchemaField>? childFields, int depth = 0)
    {
        if (element.ValueKind != JsonValueKind.Object) return string.Empty;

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

    private static string FlattenObjectArrayForCsv(JsonElement element, List<SchemaField>? childFields)
    {
        if (element.ValueKind != JsonValueKind.Array) return string.Empty;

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
}
