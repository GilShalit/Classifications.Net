using Classifications.Net.Client.Models;
using Classifications.Net.Client.Services;
using DocumentResult = Classifications.Net.Shared.Models.DocumentResult;
using DynamicAnalysis = Classifications.Net.Shared.Models.DynamicAnalysis;

namespace Classifications.Net.Tests;

public class CsvExportServiceTests
{
    [Fact]
    public void GenerateResultsCsv_IncludesGeminiModelColumnAndValue()
    {
        var schema = new AnalysisSchema
        {
            Fields = new List<SchemaField>
            {
                new() { Name = "titleEn", DisplayName = "Title", Type = FieldType.String }
            }
        };
        var results = new List<DocumentResult>
        {
            new()
            {
                FileId = "file1",
                FileName = "doc1.pdf",
                Analysis = DynamicAnalysis.Parse("{\"titleEn\":\"Letter\"}"),
                GeminiModel = "gemini-3-flash-preview"
            }
        };

        var csv = new CsvExportService().GenerateResultsCsv(schema, results);
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.EndsWith(",\"GeminiModel\"", lines[0]);
        Assert.EndsWith(",\"gemini-3-flash-preview\"", lines[1]);
    }
}
