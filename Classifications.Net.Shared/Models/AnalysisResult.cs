using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Classifications.Net.Shared.Models;

/// <summary>
/// Shared JSON serialization options for exporting analysis results.
/// Uses UnsafeRelaxedJsonEscaping + UnescapedJsonElementConverter so
/// non-ASCII characters (Polish, Hebrew, etc.) appear as-is in JSON.
/// </summary>
public static class JsonExportOptions
{
    public static JsonSerializerOptions Default { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new UnescapedJsonElementConverter() }
    };
}

/// <summary>
/// Converter that re-writes JsonElement values through the Utf8JsonWriter
/// so the writer's Encoder setting (e.g. UnsafeRelaxedJsonEscaping) is applied
/// to string values. Without this, JsonElement.WriteTo copies raw bytes and
/// preserves \uXXXX escapes from the original JSON.
/// </summary>
public class UnescapedJsonElementConverter : JsonConverter<JsonElement>
{
    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return doc.RootElement.Clone();
    }

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
    {
        WriteElement(writer, value);
    }

    private static void WriteElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText());
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject())
                {
                    writer.WritePropertyName(prop.Name);
                    WriteElement(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteElement(writer, item);
                }
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}

/// <summary>
/// Document analysis result from Gemini API
/// </summary>
public class DocumentAnalysis
{
    [JsonPropertyName("subjects")]
    public List<string> SubjectHeadings { get; set; } = new();
    
    [JsonPropertyName("langs")]
    public List<string> Languages { get; set; } = new();
    
    [JsonPropertyName("titleHe")]
    public string TitleHebrew { get; set; } = string.Empty;
    
    [JsonPropertyName("sumHe")]
    public string SummaryHebrew { get; set; } = string.Empty;
    
    [JsonPropertyName("titleEn")]
    public string TitleEnglish { get; set; } = string.Empty;
    
    [JsonPropertyName("sumEn")]
    public string SummaryEnglish { get; set; } = string.Empty;
    
    [JsonPropertyName("creationDates")]
    public List<string> CreationDates { get; set; } = new();
    
    [JsonPropertyName("creationPlace")]
    public CreationPlace? CreationPlace { get; set; }
    
    [JsonPropertyName("authors")]
    public List<Author> Authors { get; set; } = new();
}

/// <summary>
/// Creation place with bilingual address information
/// </summary>
public class CreationPlace
{
    [JsonPropertyName("he")]
    public AddressDetails? Hebrew { get; set; }
    
    [JsonPropertyName("en")]
    public AddressDetails? English { get; set; }
    
    public bool IsEmpty => Hebrew?.IsEmpty != false && English?.IsEmpty != false;
}

/// <summary>
/// Address details
/// </summary>
public class AddressDetails
{
    [JsonPropertyName("street")]
    public string? StreetAddress { get; set; }
    
    [JsonPropertyName("city")]
    public string? City { get; set; }
    
    [JsonPropertyName("region")]
    public string? StateOrRegion { get; set; }
    
    [JsonPropertyName("ctry")]
    public string? Country { get; set; }
    
    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(StreetAddress) 
                        && string.IsNullOrEmpty(City) 
                        && string.IsNullOrEmpty(StateOrRegion) 
                        && string.IsNullOrEmpty(Country);
    
    public override string ToString()
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(StreetAddress)) parts.Add(StreetAddress);
        if (!string.IsNullOrEmpty(City)) parts.Add(City);
        if (!string.IsNullOrEmpty(StateOrRegion)) parts.Add(StateOrRegion);
        if (!string.IsNullOrEmpty(Country)) parts.Add(Country);
        return string.Join(", ", parts);
    }
}

/// <summary>
/// Author with bilingual name information
/// </summary>
public class Author
{
    [JsonPropertyName("he")]
    public AuthorName? Hebrew { get; set; }
    
    [JsonPropertyName("en")]
    public AuthorName? English { get; set; }
}

/// <summary>
/// Author name components
/// </summary>
public class AuthorName
{
    [JsonPropertyName("last")]
    public string? Surname { get; set; }
    
    [JsonPropertyName("given")]
    public string? GivenNames { get; set; }
    
    [JsonIgnore]
    public string FullName => $"{GivenNames} {Surname}".Trim();
}

/// <summary>
/// Response from analyzer endpoint
/// </summary>
public class AnalyzerResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    
    [JsonPropertyName("rawText")]
    public string? RawText { get; set; }
    
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Individual document result with file info and analysis
/// </summary>
public class DocumentResult
{
    public string FileId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// Sub-folder path relative to the analyzed folder; empty for files directly in it
    /// </summary>
    [JsonPropertyName("subFolder")]
    public string SubFolder { get; set; } = string.Empty;

    [JsonPropertyName("fileUrl")]
    public string FileUrl => $"https://drive.google.com/file/d/{FileId}/view";
    
    /// <summary>
    /// Dynamic analysis result that adapts to any schema structure
    /// </summary>
    public DynamicAnalysis? Analysis { get; set; }
    
    /// <summary>
    /// Raw JSON response (excluded from JSON export)
    /// </summary>
    [JsonIgnore]
    public string? RawJson { get; set; }
    
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
    
    /// <summary>
    /// File size in megabytes (one decimal place)
    /// </summary>
    [JsonPropertyName("fileSizeMB")]
    public double FileSizeMB { get; set; }
    
    /// <summary>
    /// Analysis duration in whole seconds
    /// </summary>
    [JsonPropertyName("analysisDurationSeconds")]
    public int AnalysisDurationSeconds { get; set; }

    /// <summary>
    /// Gemini model used to analyze this file (from the UI setting at run time)
    /// </summary>
    [JsonPropertyName("geminiModel")]
    public string GeminiModel { get; set; } = string.Empty;
}

/// <summary>
/// Error information for failed document processing
/// </summary>
public class DocumentError
{
    public string FileId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public string? RawResponse { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Complete analysis results for export
/// </summary>
public class AnalysisResultsExport
{
    [JsonPropertyName("folderId")]
    public string FolderId { get; set; } = string.Empty;

    [JsonPropertyName("folderPath")]
    public string FolderPath { get; set; } = string.Empty;
    
    [JsonPropertyName("processedAt")]
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
    
    [JsonPropertyName("documents")]
    public List<DocumentResult> Documents { get; set; } = new();
    
    [JsonPropertyName("errors")]
    public List<DocumentError> Errors { get; set; } = new();
}

/// <summary>
/// Dynamic analysis result that can handle any schema structure
/// </summary>
public class DynamicAnalysis
{
    /// <summary>
    /// All fields parsed from the JSON response
    /// </summary>
    public Dictionary<string, JsonElement> Fields { get; set; } = new();

    /// <summary>
    /// Returns true if this is a simplified single-page "Archive Page" response
    /// </summary>
    [JsonIgnore]
    public bool IsArchivePageOnly => 
        Fields.Count == 1 && 
        Fields.TryGetValue("class", out var classValue) && 
        classValue.ValueKind == JsonValueKind.String &&
        classValue.GetString() == "Archive Page";

    /// <summary>
    /// Get a field value as a specific type
    /// </summary>
    public T? GetField<T>(string fieldName)
    {
        if (!Fields.TryGetValue(fieldName, out var element))
            return default;
        
        try
        {
            return element.Deserialize<T>();
        }
        catch
        {
            return default;
        }
    }

    /// <summary>
    /// Get a field value as string
    /// </summary>
    public string? GetString(string fieldName)
    {
        if (!Fields.TryGetValue(fieldName, out var element))
            return null;
        
        return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();
    }

    /// <summary>
    /// Get a field value as string array
    /// </summary>
    public List<string>? GetStringArray(string fieldName)
    {
        if (!Fields.TryGetValue(fieldName, out var element))
            return null;
        
        if (element.ValueKind != JsonValueKind.Array)
            return null;
        
        var result = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
            if (value != null)
                result.Add(value);
        }
        return result;
    }

    /// <summary>
    /// Check if a field exists
    /// </summary>
    public bool HasField(string fieldName) => Fields.ContainsKey(fieldName);

    /// <summary>
    /// Get the raw JsonElement for a field
    /// </summary>
    public JsonElement? GetRawField(string fieldName)
    {
        return Fields.TryGetValue(fieldName, out var element) ? element : null;
    }

    /// <summary>
    /// Parse a JSON string into a DynamicAnalysis object
    /// </summary>
    public static DynamicAnalysis? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var analysis = new DynamicAnalysis();
            
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                analysis.Fields[property.Name] = property.Value.Clone();
            }
            
            return analysis;
        }
        catch
        {
            return null;
        }
    }
}

