using System.Text;
using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Services;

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
                    var objectDescription = BuildObjectDescription(field, isInArray: false);
                    sb.AppendLine($"{indentStr}\"{field.Name}\": \"{objectDescription}\"{comma}");
                    break;

                case FieldType.ObjectArray:
                    var arrayDescription = BuildObjectDescription(field, isInArray: true);
                    sb.AppendLine($"{indentStr}\"{field.Name}\": \"{arrayDescription}\"{comma}");
                    break;
            }
        }
    }

    /// <summary>
    /// Build a natural language description for an Object or ObjectArray field
    /// </summary>
    private string BuildObjectDescription(SchemaField field, bool isInArray = false)
    {
        var sb = new StringBuilder();
        
        // Start with the field's own instruction
        sb.Append(field.PromptInstruction);
        
        // Describe the structure
        if (field.ChildFields != null && field.ChildFields.Count > 0)
        {
            // Check if we have multiple Object-type children - if so, use structured format
            var objectChildren = field.ChildFields
                .Where(f => f.Type == FieldType.Object || f.Type == FieldType.ObjectArray)
                .ToList();
            
            if (objectChildren.Count >= 2)
            {
                // Use the new structured format for multiple object children
                sb.Append(isInArray 
                    ? ". Each item should have " 
                    : ". This object should have ");
                
                // List the child object names
                var childNames = objectChildren.Select(c => $"'{c.Name}'").ToList();
                sb.Append($"{objectChildren.Count} child objects called {string.Join(" and ", childNames)}. ");
                
                // Describe each child object separately
                foreach (var child in objectChildren)
                {
                    sb.Append(DescribeObjectChildInDetail(child));
                    sb.Append(" ");
                }
            }
            else
            {
                // Original behavior for simple cases
                sb.Append(isInArray 
                    ? ". Each item should have " 
                    : ". This object should have ");
                sb.Append(DescribeChildFields(field.ChildFields));
            }
        }

        // MaxItems only applies to arrays
        if (isInArray && field.MaxItems.HasValue)
        {
            sb.Append($" (max {field.MaxItems} items)");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Describe an Object-type child field with its properties in detail
    /// </summary>
    private string DescribeObjectChildInDetail(SchemaField field)
    {
        var sb = new StringBuilder();
        sb.Append($"The '{field.Name}' child object will have {field.PromptInstruction.ToLower()}");
        
        if (field.ChildFields != null && field.ChildFields.Count > 0)
        {
            sb.Append($" with {field.ChildFields.Count} properties in it.");
            
            // Describe each property
            var propertyDescriptions = new List<string>();
            foreach (var child in field.ChildFields)
            {
                propertyDescriptions.Add(DescribeField(child));
            }
            
            // Join with proper grammar
            if (propertyDescriptions.Count == 1)
            {
                sb.Append($" {char.ToUpper(propertyDescriptions[0][0])}{propertyDescriptions[0].Substring(1)}.");
            }
            else if (propertyDescriptions.Count == 2)
            {
                sb.Append($" {char.ToUpper(propertyDescriptions[0][0])}{propertyDescriptions[0].Substring(1)}, and {propertyDescriptions[1]}.");
            }
            else
            {
                var allButLast = propertyDescriptions.Take(propertyDescriptions.Count - 1);
                sb.Append($" {char.ToUpper(allButLast.First()[0])}{allButLast.First().Substring(1)}, ");
                sb.Append(string.Join(", ", allButLast.Skip(1)));
                sb.Append($", and {propertyDescriptions.Last()}.");
            }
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
            case FieldType.ObjectArray:
                return DescribeObjectField(field, isArray: field.Type == FieldType.ObjectArray);

            default:
                return $"'{field.Name}'";
        }
    }

    /// <summary>
    /// Describe an Object or ObjectArray field in natural language
    /// </summary>
    private string DescribeObjectField(SchemaField field, bool isArray)
    {
        var prefix = isArray 
            ? $"an array called '{field.Name}' for" 
            : $"a child object called '{field.Name}' for";
        var desc = $"{prefix} {field.PromptInstruction.ToLower()}";
        
        if (field.ChildFields != null && field.ChildFields.Count > 0)
        {
            desc += isArray 
                ? $", where each item has {DescribeChildFields(field.ChildFields)}" 
                : $" which should have {DescribeChildFields(field.ChildFields)}";
        }
        
        return desc;
    }
}
