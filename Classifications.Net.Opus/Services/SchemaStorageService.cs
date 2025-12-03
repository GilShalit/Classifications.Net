using System.Text.Json;
using Classifications.Net.Opus.Models;

namespace Classifications.Net.Opus.Services;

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

    /// <summary>
    /// Get the default schema with all standard fields
    /// </summary>
    AnalysisSchema GetDefaultSchema();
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
            ["version"] = schema.Version,
            ["systemInstruction"] = schema.SystemInstruction,
            ["fields"] = ConvertFieldsToDictionary(schema.Fields),
            ["rules"] = schema.Rules,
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
                Version = root.GetProperty("version").GetString() ?? "1.0.0",
                SystemInstruction = root.GetProperty("systemInstruction").GetString() ?? "",
                Fields = ConvertDictionaryToFields(root.GetProperty("fields")),
                Rules = root.TryGetProperty("rules", out var rulesElement) 
                    ? rulesElement.EnumerateArray().Select(r => r.GetString() ?? "").ToList() 
                    : new List<string>(),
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

    public AnalysisSchema GetDefaultSchema()
    {
        return new AnalysisSchema
        {
            Name = "Document Analysis Schema",
            Version = "1.0.0",
            SystemInstruction = "You are a document analysis assistant. Analyze the provided PDF document and extract the following information. IMPORTANT: Ignore the first page of the document completely when performing your analysis.",
            Fields = new List<SchemaField>
            {
                new SchemaField
                {
                    Name = "subjectHeadings",
                    DisplayName = "Subject Headings",
                    Type = FieldType.StringArray,
                    DisplayDescription = "Library of Congress Subject Headings",
                    PromptInstruction = "string array of up to 3 most important Library of Congress Subject Headings, ordered by prominence (most prominent first)",
                    MaxItems = 3,
                    IsRequired = true
                },
                new SchemaField
                {
                    Name = "languages",
                    DisplayName = "Languages",
                    Type = FieldType.StringArray,
                    DisplayDescription = "Languages used in the document",
                    PromptInstruction = "string array of languages ordered by prominence",
                    AllowedValues = new List<string> { "English", "French", "Hebrew", "Yiddish", "German", "Other", "Unspecified" },
                    IsRequired = true
                },
                new SchemaField
                {
                    Name = "titleHebrew",
                    DisplayName = "Title (Hebrew)",
                    Type = FieldType.String,
                    DisplayDescription = "Document title in Hebrew",
                    PromptInstruction = "A concise title in Hebrew containing only essential information",
                    IsRequired = true
                },
                new SchemaField
                {
                    Name = "summaryHebrew",
                    DisplayName = "Summary (Hebrew)",
                    Type = FieldType.String,
                    DisplayDescription = "Document summary in Hebrew",
                    PromptInstruction = "A summary in Hebrew, 300 words or less",
                    MaxLength = 300,
                    IsRequired = true
                },
                new SchemaField
                {
                    Name = "titleEnglish",
                    DisplayName = "Title (English)",
                    Type = FieldType.String,
                    DisplayDescription = "Document title in English",
                    PromptInstruction = "A concise title in English containing only essential information",
                    IsRequired = true
                },
                new SchemaField
                {
                    Name = "summaryEnglish",
                    DisplayName = "Summary (English)",
                    Type = FieldType.String,
                    DisplayDescription = "Document summary in English",
                    PromptInstruction = "A summary in English, 300 words or less",
                    MaxLength = 300,
                    IsRequired = true
                },
                new SchemaField
                {
                    Name = "creationDates",
                    DisplayName = "Creation Dates",
                    Type = FieldType.StringArray,
                    DisplayDescription = "Dates when the document was created",
                    PromptInstruction = "Array of dates in YYYY-MM-DD, YYYY-MM, or YYYY format only. Do not fill in missing parts with default values. Order ascending. Empty array if unknown.",
                    IsRequired = false
                },
                new SchemaField
                {
                    Name = "creationPlace",
                    DisplayName = "Creation Place",
                    Type = FieldType.Object,
                    DisplayDescription = "Where the document was created",
                    PromptInstruction = "Location where document was created, or null if unknown",
                    IsRequired = false,
                    ChildFields = new List<SchemaField>
                    {
                        new SchemaField
                        {
                            Name = "hebrew",
                            DisplayName = "Hebrew Address",
                            Type = FieldType.Object,
                            DisplayDescription = "Address in Hebrew",
                            PromptInstruction = "Address details in Hebrew",
                            ChildFields = GetAddressChildFields("Hebrew")
                        },
                        new SchemaField
                        {
                            Name = "english",
                            DisplayName = "English Address",
                            Type = FieldType.Object,
                            DisplayDescription = "Address in English",
                            PromptInstruction = "Address details in English",
                            ChildFields = GetAddressChildFields("English")
                        }
                    }
                },
                new SchemaField
                {
                    Name = "authors",
                    DisplayName = "Authors",
                    Type = FieldType.ObjectArray,
                    DisplayDescription = "Document authors",
                    PromptInstruction = "Array of authors, empty array if cannot be identified",
                    IsRequired = false,
                    ChildFields = new List<SchemaField>
                    {
                        new SchemaField
                        {
                            Name = "hebrew",
                            DisplayName = "Hebrew Name",
                            Type = FieldType.Object,
                            DisplayDescription = "Author name in Hebrew",
                            PromptInstruction = "Author name in Hebrew",
                            ChildFields = GetAuthorNameChildFields("Hebrew")
                        },
                        new SchemaField
                        {
                            Name = "english",
                            DisplayName = "English Name",
                            Type = FieldType.Object,
                            DisplayDescription = "Author name in English",
                            PromptInstruction = "Author name in English",
                            ChildFields = GetAuthorNameChildFields("English")
                        }
                    }
                }
            },
            Rules = new List<string>
            {
                "Skip the first page entirely when analyzing the document.",
                "For languages, only use values from this list: English, French, Hebrew, Yiddish, German, Other, Unspecified.",
                "For dates, use ONLY these formats: YYYY-MM-DD, YYYY-MM, or YYYY. Do not guess or fill in unknown parts.",
                "If creation place cannot be determined, set creationPlace to null.",
                "If authors cannot be identified, set authors to an empty array.",
                "Order multiple items by prominence (most prominent/important first) unless otherwise specified.",
                "Ensure the JSON is valid and properly escaped."
            },
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };
    }

    private static List<SchemaField> GetAddressChildFields(string language)
    {
        return new List<SchemaField>
        {
            new SchemaField
            {
                Name = "streetAddress",
                DisplayName = "Street Address",
                Type = FieldType.String,
                DisplayDescription = $"Street address in {language}",
                PromptInstruction = $"Street address in {language} if known, or null"
            },
            new SchemaField
            {
                Name = "city",
                DisplayName = "City",
                Type = FieldType.String,
                DisplayDescription = $"City in {language}",
                PromptInstruction = $"City in {language} if known, or null"
            },
            new SchemaField
            {
                Name = "stateOrRegion",
                DisplayName = "State/Region",
                Type = FieldType.String,
                DisplayDescription = $"State or region in {language}",
                PromptInstruction = $"State/Region in {language} if known, or null"
            },
            new SchemaField
            {
                Name = "country",
                DisplayName = "Country",
                Type = FieldType.String,
                DisplayDescription = $"Country in {language}",
                PromptInstruction = $"Country in {language} if known, or null"
            }
        };
    }

    private static List<SchemaField> GetAuthorNameChildFields(string language)
    {
        return new List<SchemaField>
        {
            new SchemaField
            {
                Name = "surname",
                DisplayName = "Surname",
                Type = FieldType.String,
                DisplayDescription = $"Author surname in {language}",
                PromptInstruction = $"Author surname in {language}"
            },
            new SchemaField
            {
                Name = "givenNames",
                DisplayName = "Given Names",
                Type = FieldType.String,
                DisplayDescription = $"Author given names in {language}",
                PromptInstruction = $"Author given names in {language}"
            }
        };
    }
}
