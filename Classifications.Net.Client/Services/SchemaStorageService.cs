using System.Text.Json;
using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Service for storing and retrieving analysis schemas
/// </summary>
public interface ISchemaStorageService
{
    /// <summary>
    /// Save schema to local storage
    /// </summary>
    Task SaveSchemaAsync(AnalysisSchema schema);

    /// <summary>
    /// Load schema from local storage
    /// </summary>
    Task<AnalysisSchema?> LoadSchemaAsync();

    /// <summary>
    /// Export schema as JSON string (for file download)
    /// </summary>
    string ExportToJson(AnalysisSchema schema);

    /// <summary>
    /// Import schema from JSON string (from file upload)
    /// </summary>
    AnalysisSchema? ImportFromJson(string json);
}

public class SchemaStorageService : ISchemaStorageService
{
    private readonly ILocalStorageService _localStorage;
    private const string StorageKey = "analysis_schema";

    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public SchemaStorageService(ILocalStorageService localStorage)
    {
        _localStorage = localStorage;
    }

    public async Task SaveSchemaAsync(AnalysisSchema schema)
    {
        schema.ModifiedAt = DateTime.UtcNow;
        await _localStorage.SetItemAsync(StorageKey, schema);
    }

    public async Task<AnalysisSchema?> LoadSchemaAsync()
    {
        return await _localStorage.GetItemAsync<AnalysisSchema>(StorageKey);
    }

    public string ExportToJson(AnalysisSchema schema)
    {
        // Convert to dictionary format for export (field names as keys)
        var exportObject = new Dictionary<string, object?>
        {
            ["name"] = schema.Name,
            ["systemInstruction"] = schema.SystemInstruction,
            ["fields"] = ConvertFieldsToDictionary(schema.Fields),
            ["rules"] = schema.Rules,
            ["enablePostProcessing"] = schema.EnablePostProcessing,
            ["createdAt"] = schema.CreatedAt,
            ["modifiedAt"] = schema.ModifiedAt
        };
        
        var json = JsonSerializer.Serialize(exportObject, _jsonOptions);
        
        // Add comment header with type options
        var header = """
            // Schema Field Type Options:
            //   - "string"      : Single string value
            //   - "array"       : Array of strings
            //   - "object"      : Nested object with childFields
            //   - "objectArray" : Array of objects with childFields
            //

            """;
        
        return header + json;
    }

    public AnalysisSchema? ImportFromJson(string json)
    {
        try
        {
            // Strip comment lines from the beginning of the file
            var lines = json.Split('\n');
            var jsonLines = lines.SkipWhile(line => line.TrimStart().StartsWith("//") || string.IsNullOrWhiteSpace(line));
            var cleanJson = string.Join('\n', jsonLines);
            
            using var doc = JsonDocument.Parse(cleanJson);
            var root = doc.RootElement;
            
            var schema = new AnalysisSchema
            {
                Name = root.GetProperty("name").GetString() ?? "Unnamed Schema",
                SystemInstruction = root.GetProperty("systemInstruction").GetString() ?? "",
                Fields = ConvertDictionaryToFields(root.GetProperty("fields")),
                Rules = root.TryGetProperty("rules", out var rulesElement) 
                    ? rulesElement.EnumerateArray().Select(r => r.GetString() ?? "").ToList() 
                    : new List<string>(),
                EnablePostProcessing = root.TryGetProperty("enablePostProcessing", out var epp)
                    && epp.ValueKind == JsonValueKind.True,
                CreatedAt = root.TryGetProperty("createdAt", out var createdAt) 
                    ? createdAt.GetDateTime() 
                    : DateTime.UtcNow,
                ModifiedAt = root.TryGetProperty("modifiedAt", out var modifiedAt) 
                    ? modifiedAt.GetDateTime() 
                    : DateTime.UtcNow
            };
            
            return schema;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Converts a list of SchemaFields to a dictionary keyed by field name (for export)
    /// </summary>
    private Dictionary<string, object?> ConvertFieldsToDictionary(List<SchemaField> fields)
    {
        var dict = new Dictionary<string, object?>();
        
        foreach (var field in fields)
        {
            var fieldObj = new Dictionary<string, object?>
            {
                ["displayName"] = field.DisplayName,
                ["type"] = field.Type switch
                {
                    FieldType.String => "string",
                    FieldType.StringArray => "array",
                    FieldType.Object => "object",
                    FieldType.ObjectArray => "objectArray",
                    _ => "string"
                },
                ["displayDescription"] = field.DisplayDescription,
                ["promptInstruction"] = field.PromptInstruction,
                ["isRequired"] = field.IsRequired,
                ["allowedValues"] = field.AllowedValues,
                ["childFields"] = field.ChildFields != null ? ConvertFieldsToDictionary(field.ChildFields) : null,
                ["maxItems"] = field.MaxItems,
                ["maxLength"] = field.MaxLength
            };
            
            if (!dict.TryAdd(field.Name, fieldObj))
            {
                throw new InvalidOperationException(
                    $"Schema contains duplicate field name '{field.Name}'. Field names must be unique for export.");
            }
        }
        
        return dict;
    }

    /// <summary>
    /// Converts a dictionary JSON element back to a list of SchemaFields (for import)
    /// </summary>
    private List<SchemaField> ConvertDictionaryToFields(JsonElement fieldsElement)
    {
        var fields = new List<SchemaField>();
        
        foreach (var property in fieldsElement.EnumerateObject())
        {
            var fieldName = property.Name;
            var fieldObj = property.Value;
            
            var field = new SchemaField
            {
                Name = fieldName,
                DisplayName = fieldObj.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "",
                Type = fieldObj.TryGetProperty("type", out var t) ? ParseFieldType(t.GetString()) : FieldType.String,
                DisplayDescription = fieldObj.TryGetProperty("displayDescription", out var dd) ? dd.GetString() ?? "" : "",
                PromptInstruction = fieldObj.TryGetProperty("promptInstruction", out var pi) ? pi.GetString() ?? "" : "",
                IsRequired = fieldObj.TryGetProperty("isRequired", out var ir) && ir.GetBoolean(),
                AllowedValues = fieldObj.TryGetProperty("allowedValues", out var av) && av.ValueKind != JsonValueKind.Null
                    ? av.EnumerateArray().Select(v => v.GetString() ?? "").ToList()
                    : null,
                ChildFields = fieldObj.TryGetProperty("childFields", out var cf) && cf.ValueKind != JsonValueKind.Null
                    ? ConvertDictionaryToFields(cf)
                    : null,
                MaxItems = fieldObj.TryGetProperty("maxItems", out var mi) && mi.ValueKind != JsonValueKind.Null
                    ? mi.GetInt32()
                    : null,
                MaxLength = fieldObj.TryGetProperty("maxLength", out var ml) && ml.ValueKind != JsonValueKind.Null
                    ? ml.GetInt32()
                    : null
            };
            
            fields.Add(field);
        }
        
        return fields;
    }

    private static FieldType ParseFieldType(string? value)
    {
        return value switch
        {
            "string" => FieldType.String,
            "array" => FieldType.StringArray,
            "object" => FieldType.Object,
            "objectArray" => FieldType.ObjectArray,
            _ => FieldType.String
        };
    }
}
