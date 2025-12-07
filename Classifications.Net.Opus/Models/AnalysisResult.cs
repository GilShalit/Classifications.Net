using System.Text.Json;
using System.Text.Json.Serialization;

namespace Classifications.Net.Opus.Models;

/// <summary>
/// Document analysis result from Gemini API
/// Matches the JSON structure defined in DocumentAnalyzer.gs
/// </summary>
public class DocumentAnalysis
{
    [JsonPropertyName("subjectHeadings")]
    public List<string> SubjectHeadings { get; set; } = new();
    
    [JsonPropertyName("languages")]
    public List<string> Languages { get; set; } = new();
    
    [JsonPropertyName("titleHebrew")]
    public string TitleHebrew { get; set; } = string.Empty;
    
    [JsonPropertyName("summaryHebrew")]
    public string SummaryHebrew { get; set; } = string.Empty;
    
    [JsonPropertyName("titleEnglish")]
    public string TitleEnglish { get; set; } = string.Empty;
    
    [JsonPropertyName("summaryEnglish")]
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
    [JsonPropertyName("hebrew")]
    public AddressDetails? Hebrew { get; set; }
    
    [JsonPropertyName("english")]
    public AddressDetails? English { get; set; }
    
    public bool IsEmpty => Hebrew?.IsEmpty != false && English?.IsEmpty != false;
}

/// <summary>
/// Address details
/// </summary>
public class AddressDetails
{
    [JsonPropertyName("streetAddress")]
    public string? StreetAddress { get; set; }
    
    [JsonPropertyName("city")]
    public string? City { get; set; }
    
    [JsonPropertyName("stateOrRegion")]
    public string? StateOrRegion { get; set; }
    
    [JsonPropertyName("country")]
    public string? Country { get; set; }
    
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
    [JsonPropertyName("hebrew")]
    public AuthorName? Hebrew { get; set; }
    
    [JsonPropertyName("english")]
    public AuthorName? English { get; set; }
}

/// <summary>
/// Author name components
/// </summary>
public class AuthorName
{
    [JsonPropertyName("surname")]
    public string? Surname { get; set; }
    
    [JsonPropertyName("givenNames")]
    public string? GivenNames { get; set; }
    
    public string FullName => $"{GivenNames} {Surname}".Trim();
}

/// <summary>
/// Response from Google Apps Script analyzer endpoint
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
    /// Raw JSON string for reference
    /// </summary>
    public string RawJson { get; set; } = string.Empty;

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
            var analysis = new DynamicAnalysis { RawJson = json };
            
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

