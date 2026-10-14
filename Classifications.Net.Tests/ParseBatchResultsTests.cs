using Classifications.Net.Client.Services;
using Classifications.Net.Shared.Api;
using Classifications.Net.Shared.Models;
using Classifications.Net.Tests.Helpers;
using Moq;

namespace Classifications.Net.Tests;

public class ParseBatchResultsTests
{
    private readonly Mock<IGeminiResponseParserService> _parserMock = new();

    private AzureBatchAnalyzerService CreateService()
    {
        return new AzureBatchAnalyzerService(new HttpClient(), _parserMock.Object);
    }

    [Fact]
    public void ParseBatchResults_AllParsedSuccessfully_ReturnsAllResults()
    {
        var builder = new BatchTestDataBuilder(3);
        var fileMap = builder.BuildSharedFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        _parserMock
            .Setup(p => p.TryParseDynamicAnalysis(It.IsAny<string>()))
            .Returns((string raw) => (DynamicAnalysis.Parse(raw), null));

        var service = CreateService();
        var (results, errors) = service.ParseBatchResults(batchResponse, fileMap);

        Assert.Equal(3, results.Count);
        Assert.Empty(errors);
        Assert.All(results, r => Assert.NotNull(r.Analysis));
    }

    [Fact]
    public void ParseBatchResults_ParseFailure_MovesToErrors()
    {
        var builder = new BatchTestDataBuilder(3);
        var fileMap = builder.BuildSharedFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        _parserMock
            .Setup(p => p.TryParseDynamicAnalysis(It.IsAny<string>()))
            .Returns((string raw) =>
            {
                // Fail for file-2 only
                if (raw.Contains("Document 2"))
                    return (null, "Parse error");
                return (DynamicAnalysis.Parse(raw), null);
            });

        var service = CreateService();
        var (results, errors) = service.ParseBatchResults(batchResponse, fileMap);

        Assert.Equal(2, results.Count);
        Assert.Single(errors);
        Assert.Equal("file-2", errors[0].FileId);
        Assert.Contains("Failed to parse", errors[0].Error);
    }

    [Fact]
    public void ParseBatchResults_EmptyRawText_MovesToErrors()
    {
        var fileMap = new BatchTestDataBuilder(2).BuildSharedFileMap();
        var batchResponse = new GetBatchResultsResponse
        {
            Success = true,
            Results = new()
            {
                new BatchFileResult { FileId = "file-1", FileName = "document-1.pdf", RawText = "" },
                new BatchFileResult { FileId = "file-2", FileName = "document-2.pdf", RawText = BatchTestDataBuilder.BuildSampleJson(2) }
            }
        };

        _parserMock
            .Setup(p => p.TryParseDynamicAnalysis(It.IsAny<string>()))
            .Returns((string raw) => (DynamicAnalysis.Parse(raw), null));

        var service = CreateService();
        var (results, errors) = service.ParseBatchResults(batchResponse, fileMap);

        Assert.Single(results);
        Assert.Single(errors);
        Assert.Equal("file-1", errors[0].FileId);
        Assert.Contains("No analysis text", errors[0].Error);
    }

    [Fact]
    public void ParseBatchResults_FileSizeMapping_SetsFileSizeMB()
    {
        var fileMap = new Dictionary<string, DriveFile>
        {
            ["file-1"] = new DriveFile { Id = "file-1", Name = "doc.pdf", Size = "5242880" } // 5 MB
        };

        var batchResponse = new GetBatchResultsResponse
        {
            Success = true,
            Results = new()
            {
                new BatchFileResult { FileId = "file-1", FileName = "doc.pdf", RawText = BatchTestDataBuilder.BuildSampleJson(1) }
            }
        };

        _parserMock
            .Setup(p => p.TryParseDynamicAnalysis(It.IsAny<string>()))
            .Returns((string raw) => (DynamicAnalysis.Parse(raw), null));

        var service = CreateService();
        var (results, _) = service.ParseBatchResults(batchResponse, fileMap);

        Assert.Single(results);
        Assert.Equal(5.0, results[0].FileSizeMB);
    }

    [Fact]
    public void ParseBatchResults_BatchErrors_AddedToDocumentErrors()
    {
        var builder = new BatchTestDataBuilder(3)
            .MoveToErrors("file-2", "file-3");
        var fileMap = builder.BuildSharedFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        _parserMock
            .Setup(p => p.TryParseDynamicAnalysis(It.IsAny<string>()))
            .Returns((string raw) => (DynamicAnalysis.Parse(raw), null));

        var service = CreateService();
        var (results, errors) = service.ParseBatchResults(batchResponse, fileMap);

        Assert.Single(results);
        Assert.Equal("file-1", results[0].FileId);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.FileId == "file-2");
        Assert.Contains(errors, e => e.FileId == "file-3");
    }
}
