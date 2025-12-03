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
                    sb.AppendLine($"{indentStr}\"{field.Name}\": [\"{arrayInstruction}\"]{comma}");
                    break;

                case FieldType.Object:
                    sb.AppendLine($"{indentStr}\"{field.Name}\": {{");
                    if (field.ChildFields != null && field.ChildFields.Count > 0)
                    {
                        GenerateJsonStructure(sb, field.ChildFields, indent + 1);
                    }
                    sb.AppendLine($"{indentStr}}}{comma}");
                    break;

                case FieldType.ObjectArray:
                    sb.AppendLine($"{indentStr}\"{field.Name}\": [");
                    sb.AppendLine($"{indentStr}  {{");
                    if (field.ChildFields != null && field.ChildFields.Count > 0)
                    {
                        GenerateJsonStructure(sb, field.ChildFields, indent + 2);
                    }
                    sb.AppendLine($"{indentStr}  }}");
                    sb.AppendLine($"{indentStr}]{comma}");
                    break;
            }
        }
    }
}

