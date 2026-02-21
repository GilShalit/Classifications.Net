using System.Text;
using Classifications.Net.Client.Models;

namespace Classifications.Net.Client.Services;

/// <summary>
/// Service for parsing Gemini API responses into structured analysis results.
/// Handles JSON extraction, malformed JSON fixing, and markdown code block parsing.
/// </summary>
public interface IGeminiResponseParserService
{
    /// <summary>
    /// Attempts to parse raw Gemini response text into a DynamicAnalysis object.
    /// </summary>
    /// <param name="rawText">The raw text response from Gemini API.</param>
    /// <returns>A tuple containing the parsed analysis (if successful) or an error message.</returns>
    (DynamicAnalysis? Analysis, string? Error) TryParseDynamicAnalysis(string rawText);
}

/// <summary>
/// Implementation of Gemini response parsing with multiple fallback strategies.
/// </summary>
public class GeminiResponseParserService : IGeminiResponseParserService
{
    /// <inheritdoc />
    public (DynamicAnalysis? Analysis, string? Error) TryParseDynamicAnalysis(string rawText)
    {
        // First, try direct parsing
        var analysis = DynamicAnalysis.Parse(rawText);
        if (analysis != null && analysis.Fields.Count > 0)
            return (analysis, null);

        // Try to fix common Gemini JSON issues (unescaped quotes in strings)
        var fixedJson = FixUnescapedQuotesInJson(rawText);
        if (fixedJson != rawText)
        {
            analysis = DynamicAnalysis.Parse(fixedJson);
            if (analysis != null && analysis.Fields.Count > 0)
                return (analysis, null);
        }

        // Try to extract JSON from markdown code blocks if present
        var jsonContent = ExtractJsonFromMarkdown(rawText);
        if (jsonContent != null)
        {
            analysis = DynamicAnalysis.Parse(jsonContent);
            if (analysis != null && analysis.Fields.Count > 0)
                return (analysis, null);
        }

        return (null, "Failed to parse JSON from response");
    }

    /// <summary>
    /// Fixes unescaped double quotes inside JSON string values.
    /// Gemini sometimes outputs quotes without escaping them.
    /// </summary>
    private static string FixUnescapedQuotesInJson(string json)
    {
        var result = new StringBuilder();
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];

            if (escaped)
            {
                escaped = false;
                result.Append(c);
                continue;
            }

            if (c == '\\')
            {
                escaped = true;
                result.Append(c);
                continue;
            }

            if (c == '"')
            {
                if (!inString)
                {
                    // Starting a string
                    inString = true;
                    result.Append(c);
                }
                else
                {
                    // Could be end of string or unescaped quote inside string
                    // Check if this looks like a real string terminator:
                    // - followed by : (key end), , (value end), } (object end), ] (array end), or whitespace then one of these

                    bool looksLikeStringEnd = false;

                    // Skip whitespace after the quote to check what follows
                    int checkIndex = i + 1;
                    while (checkIndex < json.Length && char.IsWhiteSpace(json[checkIndex]))
                    {
                        checkIndex++;
                    }

                    if (checkIndex >= json.Length)
                    {
                        looksLikeStringEnd = true; // End of JSON
                    }
                    else
                    {
                        char nextNonWhitespace = json[checkIndex];
                        // These characters indicate the string has properly ended
                        looksLikeStringEnd = nextNonWhitespace is ':' or ',' or '}' or ']';
                    }

                    if (looksLikeStringEnd)
                    {
                        // This is a real string terminator
                        inString = false;
                        result.Append(c);
                    }
                    else
                    {
                        // This is an unescaped quote inside the string - escape it
                        result.Append('\\');
                        result.Append('"');
                    }
                }
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// Extracts JSON content from markdown code blocks or raw text.
    /// </summary>
    private static string? ExtractJsonFromMarkdown(string text)
    {
        // Try to find JSON in markdown code blocks
        var jsonStart = text.IndexOf("```json");
        if (jsonStart >= 0)
        {
            var contentStart = text.IndexOf('\n', jsonStart) + 1;
            var contentEnd = text.IndexOf("```", contentStart);
            if (contentEnd > contentStart)
            {
                return text[contentStart..contentEnd].Trim();
            }
        }

        // Try to find raw JSON object
        jsonStart = text.IndexOf('{');
        var jsonEnd = text.LastIndexOf('}');
        if (jsonStart >= 0 && jsonEnd > jsonStart)
        {
            return text[jsonStart..(jsonEnd + 1)];
        }

        return null;
    }
}
