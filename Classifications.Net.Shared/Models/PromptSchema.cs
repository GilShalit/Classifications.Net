using System.Text.Json;
using System.Text.Json.Serialization;

namespace Classifications.Net.Shared.Models;

/// <summary>
/// Field types supported in the schema
/// </summary>
[JsonConverter(typeof(FieldTypeJsonConverter))]
public enum FieldType
{
    String,
    StringArray,
    Object,
    ObjectArray
}

/// <summary>
/// Custom JSON converter for FieldType to use standard type names
/// </summary>
public class FieldTypeJsonConverter : JsonConverter<FieldType>
{
    public override FieldType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return value switch
        {
            "string" => FieldType.String,
            "array" => FieldType.StringArray,
            "object" => FieldType.Object,
            "objectArray" => FieldType.ObjectArray,
            _ => throw new JsonException($"Unknown FieldType value: {value}")
        };
    }

    public override void Write(Utf8JsonWriter writer, FieldType value, JsonSerializerOptions options)
    {
        var stringValue = value switch
        {
            FieldType.String => "string",
            FieldType.StringArray => "array",
            FieldType.Object => "object",
            FieldType.ObjectArray => "objectArray",
            _ => throw new JsonException($"Unknown FieldType value: {value}")
        };
        writer.WriteStringValue(stringValue);
    }
}

/// <summary>
/// Represents a single field in the analysis schema
/// </summary>
public class SchemaField
{
    /// <summary>
    /// JSON property name (e.g., "titleEn")
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// UI label (e.g., "Title (English)")
    /// </summary>
    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Field type: string, stringArray, object, objectArray
    /// </summary>
    [JsonPropertyName("type")]
    public FieldType Type { get; set; } = FieldType.String;

    /// <summary>
    /// Short UI description for schema editor
    /// </summary>
    [JsonPropertyName("displayDescription")]
    public string DisplayDescription { get; set; } = string.Empty;

    /// <summary>
    /// Full instruction text for AI prompt
    /// </summary>
    [JsonPropertyName("promptInstruction")]
    public string PromptInstruction { get; set; } = string.Empty;

    /// <summary>
    /// Whether this field is required in the output
    /// </summary>
    [JsonPropertyName("isRequired")]
    public bool IsRequired { get; set; } = false;

    /// <summary>
    /// For constrained fields (e.g., languages), list of allowed values
    /// </summary>
    [JsonPropertyName("allowedValues")]
    public List<string>? AllowedValues { get; set; }

    /// <summary>
    /// For nested objects, child field definitions
    /// </summary>
    [JsonPropertyName("childFields")]
    public List<SchemaField>? ChildFields { get; set; }

    /// <summary>
    /// Maximum items for arrays
    /// </summary>
    [JsonPropertyName("maxItems")]
    public int? MaxItems { get; set; }

    /// <summary>
    /// Maximum length for strings (word count)
    /// </summary>
    [JsonPropertyName("maxLength")]
    public int? MaxLength { get; set; }
}

/// <summary>
/// Complete schema configuration for document analysis
/// </summary>
public class AnalysisSchema
{
    /// <summary>
    /// Schema name for identification
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "Default Schema";

    /// <summary>
    /// System instruction prefix for the AI (e.g., "You are a document analysis assistant...")
    /// </summary>
    [JsonPropertyName("systemInstruction")]
    public string SystemInstruction { get; set; } = "You are a document analysis assistant. Analyze the provided PDF document and extract the following information.";

    /// <summary>
    /// Field definitions for the analysis output
    /// </summary>
    [JsonPropertyName("fields")]
    public List<SchemaField> Fields { get; set; } = new();

    /// <summary>
    /// Additional rules/instructions (e.g., "Skip first page", format constraints)
    /// </summary>
    [JsonPropertyName("rules")]
    public List<string> Rules { get; set; } = new();

    /// <summary>
    /// Whether to apply post-processing normalization (address abbreviations, etc.) to analysis results
    /// </summary>
    [JsonPropertyName("enablePostProcessing")]
    public bool EnablePostProcessing { get; set; } = false;

    /// <summary>
    /// When the schema was created
    /// </summary>
    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When the schema was last modified
    /// </summary>
    [JsonPropertyName("modifiedAt")]
    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;
}

