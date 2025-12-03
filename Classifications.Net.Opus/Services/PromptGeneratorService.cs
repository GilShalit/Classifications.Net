using System.Text;
using Classifications.Net.Opus.Models;

namespace Classifications.Net.Opus.Services;

/// <summary>
/// Service for generating AI prompts from schema definitions
/// </summary>
public interface IPromptGeneratorService
{
    /// <summary>
    /// Generate a complete prompt from an analysis schema
    /// </summary>
    string GeneratePrompt(AnalysisSchema schema);
}

public class PromptGeneratorService : IPromptGeneratorService
{
    public string GeneratePrompt(AnalysisSchema schema)
    {
        var sb = new StringBuilder();

        // System instruction
        sb.AppendLine(schema.SystemInstruction);
        sb.AppendLine();
        sb.AppendLine("Please provide your response in the following JSON format exactly:");
        sb.AppendLine();

        // Generate JSON structure example
        sb.AppendLine("{");
        GenerateJsonStructure(sb, schema.Fields, 1);
        sb.AppendLine("}");
        sb.AppendLine();

        // Add rules
        if (schema.Rules.Count > 0)
        {
            sb.AppendLine("IMPORTANT RULES:");
            for (int i = 0; i < schema.Rules.Count; i++)
            {
                sb.AppendLine($"{i + 1}. {schema.Rules[i]}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("Analyze the document now:");

        return sb.ToString();
    }

    private void GenerateJsonStructure(StringBuilder sb, List<SchemaField> fields, int indent)
    {
        var indentStr = new string(' ', indent * 2);

        for (int i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var isLast = i == fields.Count - 1;
            var comma = isLast ? "" : ",";

            switch (field.Type)
            {
                case FieldType.String:
                    var stringInstruction = field.PromptInstruction;
                    if (field.AllowedValues != null && field.AllowedValues.Count > 0)
                    {
                        stringInstruction += $" (allowed values: {string.Join(", ", field.AllowedValues)})";
                    }
                    sb.AppendLine($"{indentStr}\"{field.Name}\": \"{stringInstruction}\"{comma}");
                    break;

                case FieldType.StringArray:
                    var arrayInstruction = field.PromptInstruction;
                    if (field.AllowedValues != null && field.AllowedValues.Count > 0)
                    {
                        arrayInstruction += $" (allowed values: {string.Join(", ", field.AllowedValues)})";
                    }
                    if (field.MaxItems.HasValue)
                    {
                        arrayInstruction += $" (max {field.MaxItems} items)";
                    }
                    sb.AppendLine($"{indentStr}\"{field.Name}\": \"{arrayInstruction}\"{comma}");
                    break;

                case FieldType.Object:
                    var objectDescription = BuildObjectDescription(field);
                    sb.AppendLine($"{indentStr}\"{field.Name}\": \"{objectDescription}\"{comma}");
                    break;

                case FieldType.ObjectArray:
                    var arrayDescription = BuildObjectArrayDescription(field);
                    sb.AppendLine($"{indentStr}\"{field.Name}\": \"{arrayDescription}\"{comma}");
                    break;
            }
        }
    }

    /// <summary>
    /// Build a natural language description for an ObjectArray field
    /// </summary>
    private string BuildObjectArrayDescription(SchemaField field)
    {
        var sb = new StringBuilder();
        
        // Start with the field's own instruction
        sb.Append(field.PromptInstruction);
        
        // Describe the structure
        if (field.ChildFields != null && field.ChildFields.Count > 0)
        {
            sb.Append(". For each item, create a JSON object with ");
            sb.Append(DescribeChildFields(field.ChildFields));
        }

        if (field.MaxItems.HasValue)
        {
            sb.Append($" (max {field.MaxItems} items)");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Build a natural language description for an Object field
    /// </summary>
    private string BuildObjectDescription(SchemaField field)
    {
        var sb = new StringBuilder();
        
        // Start with the field's own instruction
        sb.Append(field.PromptInstruction);
        
        // Describe the structure
        if (field.ChildFields != null && field.ChildFields.Count > 0)
        {
            sb.Append(". This object should have ");
            sb.Append(DescribeChildFields(field.ChildFields));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Recursively describe child fields in natural language
    /// </summary>
    private string DescribeChildFields(List<SchemaField> fields)
    {
        var descriptions = new List<string>();

        foreach (var field in fields)
        {
            var desc = DescribeField(field);
            descriptions.Add(desc);
        }

        if (descriptions.Count == 1)
        {
            return descriptions[0];
        }
        else if (descriptions.Count == 2)
        {
            return $"{descriptions[0]} and {descriptions[1]}";
        }
        else
        {
            var allButLast = string.Join(", ", descriptions.Take(descriptions.Count - 1));
            return $"{allButLast}, and {descriptions.Last()}";
        }
    }

    /// <summary>
    /// Describe a single field in natural language
    /// </summary>
    private string DescribeField(SchemaField field)
    {
        switch (field.Type)
        {
            case FieldType.String:
                var stringDesc = $"a property called '{field.Name}' containing {field.PromptInstruction.ToLower()}";
                if (field.AllowedValues != null && field.AllowedValues.Count > 0)
                {
                    stringDesc += $" (allowed values: {string.Join(", ", field.AllowedValues)})";
                }
                return stringDesc;

            case FieldType.StringArray:
                var arrayDesc = $"an array called '{field.Name}' containing {field.PromptInstruction.ToLower()}";
                if (field.MaxItems.HasValue)
                {
                    arrayDesc += $" (max {field.MaxItems} items)";
                }
                return arrayDesc;

            case FieldType.Object:
                var objectDesc = $"a child object called '{field.Name}' for {field.PromptInstruction.ToLower()}";
                if (field.ChildFields != null && field.ChildFields.Count > 0)
                {
                    objectDesc += $" which should have {DescribeChildFields(field.ChildFields)}";
                }
                return objectDesc;

            case FieldType.ObjectArray:
                var objArrayDesc = $"an array called '{field.Name}' for {field.PromptInstruction.ToLower()}";
                if (field.ChildFields != null && field.ChildFields.Count > 0)
                {
                    objArrayDesc += $", where each item has {DescribeChildFields(field.ChildFields)}";
                }
                return objArrayDesc;

            default:
                return $"'{field.Name}'";
        }
    }
}
