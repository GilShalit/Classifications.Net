using System.Text.Json;
using Microsoft.JSInterop;
using Classifications.Net.Opus.Models;

namespace Classifications.Net.Opus.Services;

/// <summary>
/// Service for analyzing documents via Google Apps Script + Gemini
/// </summary>
public interface IDocumentAnalyzerService
{
    Task<(DocumentResult? Result, DocumentError? Error)> AnalyzeDocumentAsync(
        DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string scriptUrl);
}

public class DocumentAnalyzerService : IDocumentAnalyzerService
{
    private readonly IJSRuntime _jsRuntime;
    private readonly JsonSerializerOptions _jsonOptions;

    public DocumentAnalyzerService(IJSRuntime jsRuntime)
    {
        _jsRuntime = jsRuntime;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    public async Task<(DocumentResult? Result, DocumentError? Error)> AnalyzeDocumentAsync(
        DriveFile file, 
        string accessToken, 
        string geminiApiKey, 
        string scriptUrl)
    {
        try
        {
            // Prepare request payload for Google Apps Script
            var payload = new
            {
                fileId = file.Id,
                accessToken = accessToken,
                geminiApiKey = geminiApiKey
            };

            // Call Apps Script via JavaScript (handles CORS/redirects properly)
            var response = await _jsRuntime.InvokeAsync<JsonElement>("callAppsScript", scriptUrl, payload);
            
            // Parse the response - deserialize directly from JsonElement to avoid encoding issues
            var analyzerResponse = JsonSerializer.Deserialize<AnalyzerResponse>(response, _jsonOptions);

            if (analyzerResponse == null)
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = "Failed to parse analyzer response"
                });
            }

            if (!analyzerResponse.Success)
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = analyzerResponse.Error ?? "Unknown error from analyzer"
                });
            }

            // Parse the raw text from Gemini as JSON
            if (string.IsNullOrEmpty(analyzerResponse.RawText))
            {
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = "No analysis text returned from Gemini"
                });
            }

            // Try to parse the Gemini response
            var (analysis, parseError) = TryParseAnalysis(analyzerResponse.RawText);
            
            if (analysis != null)
            {
                return (new DocumentResult
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Analysis = analysis,
                    RawJson = analyzerResponse.RawText,
                    ProcessedAt = DateTime.UtcNow
                }, null);
            }
            else
            {
                // DEBUG: Download the raw response as a file for inspection
                await DownloadDebugFileAsync(file.Name, analyzerResponse.RawText, parseError);
                
                return (null, new DocumentError
                {
                    FileId = file.Id,
                    FileName = file.Name,
                    Error = $"Failed to parse Gemini response: {parseError}",
                    RawResponse = analyzerResponse.RawText
                });
            }
        }
        catch (TaskCanceledException)
        {
            return (null, new DocumentError
            {
                FileId = file.Id,
                FileName = file.Name,
                Error = "Request timed out"
            });
        }
        catch (Exception ex)
        {
            return (null, new DocumentError
            {
                FileId = file.Id,
                FileName = file.Name,
                Error = $"Exception: {ex.Message}"
            });
        }
    }

    private (DocumentAnalysis? Analysis, string? Error) TryParseAnalysis(string rawText)
    {
        try
        {
            // First, try direct parsing
            var analysis = JsonSerializer.Deserialize<DocumentAnalysis>(rawText, _jsonOptions);
            return (analysis, null);
        }
        catch (JsonException ex)
        {
            // Try to fix common Gemini JSON issues (unescaped quotes in strings)
            var fixedJson = FixUnescapedQuotesInJson(rawText);
            if (fixedJson != rawText)
            {
                try
                {
                    Console.WriteLine("DEBUG: Attempting parse with fixed quotes...");
                    var analysis = JsonSerializer.Deserialize<DocumentAnalysis>(fixedJson, _jsonOptions);
                    Console.WriteLine("DEBUG: Parse succeeded after fixing quotes!");
                    return (analysis, null);
                }
                catch (JsonException)
                {
                    // Continue to other fallbacks
                }
            }
            
            // Try to extract JSON from markdown code blocks if present
            var jsonContent = ExtractJsonFromMarkdown(rawText);
            if (jsonContent != null)
            {
                try
                {
                    var analysis = JsonSerializer.Deserialize<DocumentAnalysis>(jsonContent, _jsonOptions);
                    return (analysis, null);
                }
                catch (JsonException innerEx)
                {
                    return (null, $"JSON parse error: {innerEx.Message}");
                }
            }
            
            return (null, $"JSON parse error: {ex.Message}");
        }
    }

    /// <summary>
    /// Fixes unescaped double quotes inside JSON string values.
    /// Gemini sometimes outputs quotes without escaping them.
    /// </summary>
    private string FixUnescapedQuotesInJson(string json)
    {
        var result = new System.Text.StringBuilder();
        bool inString = false;
        bool escaped = false;
        int stringStartIndex = -1;
        
        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            char? prevChar = i > 0 ? json[i - 1] : null;
            char? nextChar = i < json.Length - 1 ? json[i + 1] : null;
            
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
                    stringStartIndex = i;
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
                        looksLikeStringEnd = nextNonWhitespace == ':' || 
                                            nextNonWhitespace == ',' || 
                                            nextNonWhitespace == '}' || 
                                            nextNonWhitespace == ']';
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

    private string? ExtractJsonFromMarkdown(string text)
    {
        // Try to find JSON in markdown code blocks
        var jsonStart = text.IndexOf("```json");
        if (jsonStart >= 0)
        {
            var contentStart = text.IndexOf('\n', jsonStart) + 1;
            var contentEnd = text.IndexOf("```", contentStart);
            if (contentEnd > contentStart)
            {
                return text.Substring(contentStart, contentEnd - contentStart).Trim();
            }
        }

        // Try to find raw JSON object
        jsonStart = text.IndexOf('{');
        var jsonEnd = text.LastIndexOf('}');
        if (jsonStart >= 0 && jsonEnd > jsonStart)
        {
            return text.Substring(jsonStart, jsonEnd - jsonStart + 1);
        }

        return null;
    }

    /// <summary>
    /// DEBUG: Downloads the raw Gemini response as a file for hex inspection
    /// </summary>
    private async Task DownloadDebugFileAsync(string fileName, string rawText, string? parseError)
    {
        try
        {
            // Create a safe filename
            var safeFileName = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var debugFileName = $"debug_{safeFileName}_{timestamp}.json";

            // Log to browser console
            Console.WriteLine($"=== DEBUG: JSON Parse Error ===");
            Console.WriteLine($"File: {fileName}");
            Console.WriteLine($"Error: {parseError}");
            
            // Log bytes around the error position extracted from the error message
            LogBytesAroundError(rawText, parseError);

            // Trigger file download so user can inspect with hex editor
            await _jsRuntime.InvokeVoidAsync("downloadFile", debugFileName, rawText, "application/json");
            Console.WriteLine($"DEBUG: Raw response downloaded as: {debugFileName}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"DEBUG: Failed to download debug file: {ex.Message}");
        }
    }

    /// <summary>
    /// Logs the hex bytes around the suspected error position
    /// </summary>
    private void LogBytesAroundError(string rawText, string? parseError)
    {
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(rawText);
            
            Console.WriteLine($"DEBUG: Total bytes: {bytes.Length}");
            Console.WriteLine($"DEBUG: Total chars: {rawText.Length}");

            // Count different line ending types
            int lfCount = bytes.Count(b => b == 0x0A);
            int crCount = bytes.Count(b => b == 0x0D);
            Console.WriteLine($"DEBUG: LF (0x0A) count: {lfCount}, CR (0x0D) count: {crCount}");

            // SCAN FOR INVALID UTF-8 SEQUENCES
            // A byte 0xD7 should always be followed by 0x80-0xBF for valid Hebrew
            Console.WriteLine($"DEBUG: Scanning for invalid UTF-8 sequences...");
            
            var invalidPositions = new List<int>();
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                
                // Check for 2-byte UTF-8 sequences starting with 0xC0-0xDF
                if (b >= 0xC0 && b <= 0xDF)
                {
                    // Should be followed by continuation byte (0x80-0xBF)
                    if (i + 1 >= bytes.Length || bytes[i + 1] < 0x80 || bytes[i + 1] > 0xBF)
                    {
                        invalidPositions.Add(i);
                        Console.WriteLine($"DEBUG: INVALID at position {i}: 0x{b:X2} not followed by valid continuation");
                        if (i + 1 < bytes.Length)
                        {
                            Console.WriteLine($"DEBUG:   Next byte: 0x{bytes[i + 1]:X2}");
                        }
                        else
                        {
                            Console.WriteLine($"DEBUG:   Truncated - no next byte");
                        }
                        
                        // Show context around this position
                        int start = Math.Max(0, i - 10);
                        int end = Math.Min(bytes.Length, i + 10);
                        var contextBytes = bytes.Skip(start).Take(end - start).ToArray();
                        var hexString = string.Join(" ", contextBytes.Select(x => $"{x:X2}"));
                        Console.WriteLine($"DEBUG:   Context HEX ({start}-{end}): {hexString}");
                    }
                }
                
                // Check for 3-byte UTF-8 sequences starting with 0xE0-0xEF
                if (b >= 0xE0 && b <= 0xEF)
                {
                    if (i + 2 >= bytes.Length || 
                        bytes[i + 1] < 0x80 || bytes[i + 1] > 0xBF ||
                        bytes[i + 2] < 0x80 || bytes[i + 2] > 0xBF)
                    {
                        invalidPositions.Add(i);
                        Console.WriteLine($"DEBUG: INVALID 3-byte at position {i}: 0x{b:X2}");
                    }
                }
            }

            if (invalidPositions.Count == 0)
            {
                Console.WriteLine($"DEBUG: No invalid UTF-8 sequences found in raw bytes!");
                Console.WriteLine($"DEBUG: The issue may be in JSON structure, not character encoding.");
                
                // Check for unescaped control characters inside strings
                Console.WriteLine($"DEBUG: Checking for unescaped control characters in strings...");
                bool inString = false;
                bool escaped = false;
                for (int i = 0; i < rawText.Length; i++)
                {
                    char c = rawText[i];
                    
                    if (escaped)
                    {
                        escaped = false;
                        continue;
                    }
                    
                    if (c == '\\' && inString)
                    {
                        escaped = true;
                        continue;
                    }
                    
                    if (c == '"')
                    {
                        inString = !inString;
                        continue;
                    }
                    
                    // Check for control characters inside strings
                    if (inString && (c < 0x20 || c == 0x7F))
                    {
                        Console.WriteLine($"DEBUG: FOUND unescaped control char at position {i}: 0x{(int)c:X2} (char code {(int)c})");
                        
                        // Show context
                        int start = Math.Max(0, i - 20);
                        int end = Math.Min(rawText.Length, i + 20);
                        var context = rawText.Substring(start, end - start);
                        Console.WriteLine($"DEBUG: Context around position {i}: ...{context.Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t")}...");
                        
                        // Show what line this is on (for correlation with parser error)
                        int lineNum = rawText.Substring(0, i).Count(x => x == '\n');
                        int lineStart = rawText.LastIndexOf('\n', Math.Max(0, i - 1)) + 1;
                        int posInLine = i - lineStart;
                        Console.WriteLine($"DEBUG: This is on line {lineNum} (0-indexed), position {posInLine} in line");
                    }
                }
                
                // Show first 300 chars of the JSON for inspection
                Console.WriteLine($"DEBUG: First 300 chars of JSON:");
                Console.WriteLine(rawText.Substring(0, Math.Min(300, rawText.Length)));
            }
            else
            {
                Console.WriteLine($"DEBUG: Found {invalidPositions.Count} invalid UTF-8 position(s)");
            }

            // Also try to identify what line the parser reports
            if (parseError != null)
            {
                var lineMatch = System.Text.RegularExpressions.Regex.Match(parseError, @"LineNumber:\s*(\d+)");
                var byteMatch = System.Text.RegularExpressions.Regex.Match(parseError, @"BytePositionInLine:\s*(\d+)");
                
                if (lineMatch.Success && byteMatch.Success)
                {
                    int errorLine = int.Parse(lineMatch.Groups[1].Value);
                    int errorByte = int.Parse(byteMatch.Groups[1].Value);
                    
                    // System.Text.Json uses 0-indexed lines, so line 10 = 11th line
                    Console.WriteLine($"DEBUG: Parser reports Line {errorLine} (0-indexed), Byte {errorByte}");
                    
                    // Calculate position assuming 0-indexed lines with LF endings
                    var lines = rawText.Split('\n');
                    Console.WriteLine($"DEBUG: Total lines (split by LF): {lines.Length}");
                    
                    if (errorLine < lines.Length)
                    {
                        var targetLine = lines[errorLine]; // 0-indexed
                        Console.WriteLine($"DEBUG: Line {errorLine} (0-idx) length: {targetLine.Length} chars, {System.Text.Encoding.UTF8.GetByteCount(targetLine)} bytes");
                        Console.WriteLine($"DEBUG: Line {errorLine} content: {targetLine.Substring(0, Math.Min(100, targetLine.Length))}...");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"DEBUG: Error analyzing bytes: {ex.Message}");
        }
    }
}
