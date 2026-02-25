using System.Text.Json;
using System.Text.RegularExpressions;
using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Post-processes DynamicAnalysis results after Gemini response parsing.
/// Normalizes address components (US states, countries, regions) based on schema field structure.
/// </summary>
public interface IPostProcessingService
{
    /// <summary>
    /// Applies post-processing normalization to a DynamicAnalysis result.
    /// Modifies the analysis in-place by rebuilding normalized JSON for address fields.
    /// </summary>
    /// <param name="analysis">The parsed analysis to normalize</param>
    /// <param name="schema">The schema defining which fields are address-type</param>
    void Apply(DynamicAnalysis analysis, AnalysisSchema schema);
}

public class PostProcessingService : IPostProcessingService
{
    // Address child field names that identify an address-type object
    private static readonly HashSet<string> AddressChildFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "street", "city", "region", "ctry"
    };

    public void Apply(DynamicAnalysis analysis, AnalysisSchema schema)
    {
        if (analysis?.Fields == null || schema?.Fields == null)
            return;

        foreach (var field in schema.Fields)
        {
            if (!analysis.Fields.TryGetValue(field.Name, out var element))
                continue;

            var normalized = NormalizeField(element, field);
            if (normalized.HasValue)
            {
                analysis.Fields[field.Name] = normalized.Value;
            }
        }

        // Generate comsTitle for Communication Documents
        GenerateComsTitle(analysis);
    }

    /// <summary>
    /// Recursively normalizes a field value based on its schema definition.
    /// Returns null if no changes were made.
    /// </summary>
    private JsonElement? NormalizeField(JsonElement element, SchemaField field)
    {
        return field.Type switch
        {
            FieldType.Object when IsAddressObject(field) =>
                NormalizeAddressObject(element),

            FieldType.Object when field.ChildFields != null =>
                NormalizeObjectChildren(element, field.ChildFields),

            FieldType.ObjectArray when IsAddressObject(field) =>
                NormalizeAddressArray(element),

            FieldType.ObjectArray when field.ChildFields != null =>
                NormalizeObjectArray(element, field.ChildFields),

            _ => null
        };
    }

    /// <summary>
    /// Checks if a field's child fields match the address pattern (street/city/region/ctry).
    /// </summary>
    private static bool IsAddressObject(SchemaField field)
    {
        if (field.ChildFields == null || field.ChildFields.Count == 0)
            return false;

        // Check if any child is directly an address field
        var childNames = field.ChildFields.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (childNames.Overlaps(AddressChildFieldNames))
            return true;

        // Check if children are wrappers (e.g., "he"/"en") containing address objects
        return field.ChildFields.Any(child =>
            child.Type == FieldType.Object &&
            child.ChildFields != null &&
            child.ChildFields.Select(gc => gc.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .Overlaps(AddressChildFieldNames));
    }

    /// <summary>
    /// Normalizes a single address object (may have direct address fields or wrapper children like he/en).
    /// </summary>
    private JsonElement? NormalizeAddressObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        var changed = false;
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                // Could be a wrapper (he/en) containing address fields, or a direct address object
                var innerNormalized = NormalizeAddressLeaf(prop.Value);
                if (innerNormalized.HasValue)
                {
                    writer.WritePropertyName(prop.Name);
                    innerNormalized.Value.WriteTo(writer);
                    changed = true;
                }
                else
                {
                    writer.WritePropertyName(prop.Name);
                    prop.Value.WriteTo(writer);
                }
            }
            else if (AddressChildFieldNames.Contains(prop.Name))
            {
                // Direct address field at this level
                var normalized = NormalizeAddressFieldValue(prop.Name, prop.Value);
                if (normalized != null)
                {
                    writer.WriteString(prop.Name, normalized);
                    changed = true;
                }
                else
                {
                    writer.WritePropertyName(prop.Name);
                    prop.Value.WriteTo(writer);
                }
            }
            else
            {
                writer.WritePropertyName(prop.Name);
                prop.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
        writer.Flush();

        if (!changed)
            return null;

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Normalizes a leaf address object that directly contains street/city/region/ctry fields.
    /// </summary>
    private JsonElement? NormalizeAddressLeaf(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        // Check if this object has address child fields
        var hasAddressFields = false;
        foreach (var prop in element.EnumerateObject())
        {
            if (AddressChildFieldNames.Contains(prop.Name))
            {
                hasAddressFields = true;
                break;
            }
        }

        if (!hasAddressFields)
            return null;

        var changed = false;
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();

        foreach (var prop in element.EnumerateObject())
        {
            var normalized = NormalizeAddressFieldValue(prop.Name, prop.Value);
            if (normalized != null)
            {
                writer.WriteString(prop.Name, normalized);
                changed = true;
            }
            else
            {
                writer.WritePropertyName(prop.Name);
                prop.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
        writer.Flush();

        if (!changed)
            return null;

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Normalizes an array of address objects.
    /// </summary>
    private JsonElement? NormalizeAddressArray(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return null;

        var changed = false;
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartArray();

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                var normalized = NormalizeAddressObject(item);
                if (normalized.HasValue)
                {
                    normalized.Value.WriteTo(writer);
                    changed = true;
                }
                else
                {
                    item.WriteTo(writer);
                }
            }
            else
            {
                item.WriteTo(writer);
            }
        }

        writer.WriteEndArray();
        writer.Flush();

        if (!changed)
            return null;

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Normalizes children of a generic object based on child field definitions.
    /// </summary>
    private JsonElement? NormalizeObjectChildren(JsonElement element, List<SchemaField> childFields)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        var childFieldMap = childFields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var changed = false;

        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();

        foreach (var prop in element.EnumerateObject())
        {
            if (childFieldMap.TryGetValue(prop.Name, out var childField))
            {
                var normalized = NormalizeField(prop.Value, childField);
                if (normalized.HasValue)
                {
                    writer.WritePropertyName(prop.Name);
                    normalized.Value.WriteTo(writer);
                    changed = true;
                    continue;
                }
            }

            writer.WritePropertyName(prop.Name);
            prop.Value.WriteTo(writer);
        }

        writer.WriteEndObject();
        writer.Flush();

        if (!changed)
            return null;

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Normalizes an array of objects based on child field definitions.
    /// </summary>
    private JsonElement? NormalizeObjectArray(JsonElement element, List<SchemaField> childFields)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return null;

        var changed = false;
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartArray();

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                // Create a temporary SchemaField to reuse NormalizeObjectChildren
                var normalized = NormalizeObjectChildren(item, childFields);
                if (normalized.HasValue)
                {
                    normalized.Value.WriteTo(writer);
                    changed = true;
                }
                else
                {
                    item.WriteTo(writer);
                }
            }
            else
            {
                item.WriteTo(writer);
            }
        }

        writer.WriteEndArray();
        writer.Flush();

        if (!changed)
            return null;

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Normalizes an individual address field value based on its field name.
    /// Returns null if no normalization was needed.
    /// </summary>
    private string? NormalizeAddressFieldValue(string fieldName, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var normalized = fieldName.ToLowerInvariant() switch
        {
            "region" => NormalizeRegion(text),
            "ctry" => NormalizeCountry(text),
            "city" => NormalizeCity(text),
            _ => null
        };

        // Return null if nothing changed to avoid unnecessary rebuilds
        return normalized != null && normalized != text ? normalized : null;
    }

    // ─── Communication Document Title Generation ──────────────────────────────

    /// <summary>
    /// Generates a comsTitle field for Communication Document items by combining
    /// document type, contributors, recipient, and date.
    /// Format: "{documentType} from {contributors} to {recipient}, {date}"
    /// </summary>
    private static void GenerateComsTitle(DynamicAnalysis analysis)
    {
        if (!analysis.Fields.TryGetValue("itemClass", out var itemClassElement))
            return;

        if (itemClassElement.ValueKind != JsonValueKind.String ||
            itemClassElement.GetString() != "Communication Document")
            return;

        var docType = GetStringArrayJoined(analysis, "documentType") ?? "";
        var contributors = GetPersonArrayJoined(analysis, "contributors");
        var recipient = GetPersonJoined(analysis, "recipient");
        var date = GetStringArrayJoined(analysis, "date");

        var result = docType;

        if (!string.IsNullOrEmpty(contributors))
            result += " from " + contributors;

        if (!string.IsNullOrEmpty(recipient))
            result += " to " + recipient;

        if (!string.IsNullOrEmpty(date))
            result += ", " + date;

        result = result.Trim();

        if (!string.IsNullOrEmpty(result))
        {
            analysis.Fields["coms_title"] = JsonSerializer.SerializeToElement(result);
        }
    }

    /// <summary>
    /// Joins a string array field into a single comma-separated string.
    /// Also handles a plain string value.
    /// </summary>
    private static string? GetStringArrayJoined(DynamicAnalysis analysis, string fieldName)
    {
        if (!analysis.Fields.TryGetValue(fieldName, out var element))
            return null;

        if (element.ValueKind == JsonValueKind.String)
            return element.GetString();

        if (element.ValueKind != JsonValueKind.Array)
            return null;

        var values = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            var val = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
            if (!string.IsNullOrWhiteSpace(val))
                values.Add(val!);
        }

        return values.Count > 0 ? string.Join(", ", values) : null;
    }

    /// <summary>
    /// Formats a single person object (with last/given child fields) as "Given Last".
    /// </summary>
    private static string? GetPersonJoined(DynamicAnalysis analysis, string fieldName)
    {
        if (!analysis.Fields.TryGetValue(fieldName, out var element))
            return null;

        if (element.ValueKind != JsonValueKind.Object)
            return null;

        return FormatPersonName(element);
    }

    /// <summary>
    /// Formats an objectArray of persons (each with last/given) as comma-separated names.
    /// </summary>
    private static string? GetPersonArrayJoined(DynamicAnalysis analysis, string fieldName)
    {
        if (!analysis.Fields.TryGetValue(fieldName, out var element))
            return null;

        if (element.ValueKind != JsonValueKind.Array)
            return null;

        var names = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                var name = FormatPersonName(item);
                if (!string.IsNullOrWhiteSpace(name))
                    names.Add(name!);
            }
        }

        return names.Count > 0 ? string.Join(", ", names) : null;
    }

    /// <summary>
    /// Formats a person JSON object with "given" and "last" properties as "Given Last".
    /// </summary>
    private static string? FormatPersonName(JsonElement personElement)
    {
        string? given = null;
        string? last = null;

        if (personElement.TryGetProperty("given", out var givenEl) && givenEl.ValueKind == JsonValueKind.String)
            given = givenEl.GetString();

        if (personElement.TryGetProperty("last", out var lastEl) && lastEl.ValueKind == JsonValueKind.String)
            last = lastEl.GetString();

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(given))
            parts.Add(given!);
        if (!string.IsNullOrWhiteSpace(last))
            parts.Add(last!);

        return parts.Count > 0 ? string.Join(" ", parts) : null;
    }

    // ─── Address Normalization Logic ────────────────────────────────────────────

    /// <summary>
    /// Normalizes a region/state value: US states, Canadian provinces, UK countries.
    /// </summary>
    private static string NormalizeRegion(string text)
    {
        var normalized = NormalizeUsStates(text);
        normalized = NormalizeCanadianProvinces(normalized);
        normalized = NormalizeUkRegions(normalized);
        return normalized;
    }

    /// <summary>
    /// Normalizes a country name to standard abbreviation.
    /// </summary>
    private static string NormalizeCountry(string text)
    {
        return NormalizeCountryNames(text);
    }

    /// <summary>
    /// Normalizes a city value — handles Washington DC and New York context.
    /// </summary>
    private static string NormalizeCity(string text)
    {
        // Normalize "Washington D.C." variants to "Washington, DC"
        var normalized = Regex.Replace(text, @"\bwashington\s*,?\s*d\.?\s*c\.?\b",
            "Washington, DC", RegexOptions.IgnoreCase);

        // Normalize "Washington, District of Columbia" to "Washington, DC"
        normalized = Regex.Replace(normalized, @"\bwashington\s*,?\s+district\s+of\s+columbia\b",
            "Washington, DC", RegexOptions.IgnoreCase);

        return normalized;
    }

    // ─── US State Abbreviations ─────────────────────────────────────────────────

    private static readonly (Regex Pattern, string Abbreviation)[] UsStatePatterns = BuildUsStatePatterns();

    private static (Regex Pattern, string Abbreviation)[] BuildUsStatePatterns()
    {
        // Order matters: multi-word states first to avoid partial matches
        var mappings = new (string Pattern, string Abbrev)[]
        {
            (@"\bnorth\s+carolina\b", "NC"),
            (@"\bsouth\s+carolina\b", "SC"),
            (@"\bnorth\s+dakota\b", "ND"),
            (@"\bsouth\s+dakota\b", "SD"),
            (@"\bwest\s+virginia\b", "WV"),
            (@"\bnew\s+hampshire\b", "NH"),
            (@"\bnew\s+jersey\b", "NJ"),
            (@"\bnew\s+mexico\b", "NM"),
            (@"\bnew\s+york\b", "NY"),
            (@"\brhode\s+island\b", "RI"),
            (@"\bdistrict\s+of\s+columbia\b", "DC"),
            (@"\balabama\b", "AL"),
            (@"\balaska\b", "AK"),
            (@"\barizona\b", "AZ"),
            (@"\barkansas\b", "AR"),
            (@"\bcalifornia\b", "CA"),
            (@"\bcolorado\b", "CO"),
            (@"\bconnecticut\b", "CT"),
            (@"\bdelaware\b", "DE"),
            (@"\bflorida\b", "FL"),
            (@"\bgeorgia\b", "GA"),
            (@"\bhawaii\b", "HI"),
            (@"\bidaho\b", "ID"),
            (@"\billinois\b", "IL"),
            (@"\bindiana\b", "IN"),
            (@"\biowa\b", "IA"),
            (@"\bkansas\b", "KS"),
            (@"\bkentucky\b", "KY"),
            (@"\blouisiana\b", "LA"),
            (@"\bmaine\b", "ME"),
            (@"\bmaryland\b", "MD"),
            (@"\bmassachusetts\b", "MA"),
            (@"\bmichigan\b", "MI"),
            (@"\bminnesota\b", "MN"),
            (@"\bmississippi\b", "MS"),
            (@"\bmissouri\b", "MO"),
            (@"\bmontana\b", "MT"),
            (@"\bnebraska\b", "NE"),
            (@"\bnevada\b", "NV"),
            (@"\bohio\b", "OH"),
            (@"\boklahoma\b", "OK"),
            (@"\boregon\b", "OR"),
            (@"\bpennsylvania\b", "PA"),
            (@"\btennessee\b", "TN"),
            (@"\btexas\b", "TX"),
            (@"\butah\b", "UT"),
            (@"\bvermont\b", "VT"),
            (@"\bvirginia\b", "VA"),
            (@"\bwashington\b", "WA"),
            (@"\bwisconsin\b", "WI"),
            (@"\bwyoming\b", "WY"),
            // Period-style abbreviations
            (@"\bn\.?\s*h\.?\b", "NH"),
            (@"\bn\.?\s*j\.?\b", "NJ"),
            (@"\bn\.?\s*c\.?\b", "NC"),
            (@"\bs\.?\s*c\.?\b", "SC"),
            (@"\bn\.?\s*m\.?\b", "NM"),
            (@"\bn\.?\s*d\.?\b", "ND"),
            (@"\bs\.?\s*d\.?\b", "SD"),
            (@"\bw\.?\s*v\.?\b", "WV"),
            (@"\br\.?\s*i\.?\b", "RI"),
            (@"\bd\.?\s*c\.?\b(?!\w)", "DC"),
        };

        return mappings.Select(m =>
            (new Regex(m.Pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled), m.Abbrev))
            .ToArray();
    }

    private static string NormalizeUsStates(string text)
    {
        foreach (var (pattern, abbrev) in UsStatePatterns)
        {
            text = pattern.Replace(text, abbrev);
        }
        return text;
    }

    // ─── Canadian Province Abbreviations ────────────────────────────────────────

    private static readonly (Regex Pattern, string Abbreviation)[] CanadianProvincePatterns = BuildCanadianProvincePatterns();

    private static (Regex Pattern, string Abbreviation)[] BuildCanadianProvincePatterns()
    {
        var mappings = new (string Pattern, string Abbrev)[]
        {
            (@"\bbritish\s+columbia\b", "BC"),
            (@"\bprince\s+edward\s+island\b", "PE"),
            (@"\bnewfoundland\s+and\s+labrador\b", "NL"),
            (@"\bnew\s+brunswick\b", "NB"),
            (@"\bnova\s+scotia\b", "NS"),
            (@"\balberta\b", "AB"),
            (@"\bsaskatchewan\b", "SK"),
            (@"\bmanitoba\b", "MB"),
            (@"\bontario\b", "ON"),
            (@"\bquebec\b", "QC"),
        };

        return mappings.Select(m =>
            (new Regex(m.Pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled), m.Abbrev))
            .ToArray();
    }

    private static string NormalizeCanadianProvinces(string text)
    {
        foreach (var (pattern, abbrev) in CanadianProvincePatterns)
        {
            text = pattern.Replace(text, abbrev);
        }
        return text;
    }

    // ─── UK Region Normalization ────────────────────────────────────────────────

    private static readonly (Regex Pattern, string Normalized)[] UkRegionPatterns = new[]
    {
        (new Regex(@"\bengland\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "England"),
        (new Regex(@"\bscotland\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Scotland"),
        (new Regex(@"\bwales\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Wales"),
        (new Regex(@"\bnorthern\s+ireland\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Northern Ireland"),
    };

    private static string NormalizeUkRegions(string text)
    {
        foreach (var (pattern, normalized) in UkRegionPatterns)
        {
            text = pattern.Replace(text, normalized);
        }
        return text;
    }

    // ─── Country Name Normalization ─────────────────────────────────────────────

    private static readonly (Regex Pattern, string Normalized)[] CountryPatterns = new[]
    {
        (new Regex(@"\b(the\s+)?united\s+states(\s+of\s+america)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "USA"),
        (new Regex(@"\bu\.?s\.?a\.?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "USA"),
        (new Regex(@"\bu\.?s\.?\b(?!\w)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "USA"),
        (new Regex(@"\bunited\s+kingdom\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "UK"),
        (new Regex(@"\bgreat\s+britain\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "UK"),
        (new Regex(@"\bu\.?k\.?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "UK"),
    };

    private static string NormalizeCountryNames(string text)
    {
        foreach (var (pattern, normalized) in CountryPatterns)
        {
            text = pattern.Replace(text, normalized);
        }
        return text;
    }
}
