using Classifications.Net.Client.Helpers;
using Classifications.Net.Client.Services;
using Classifications.Net.Shared.Api;
using Classifications.Net.Shared.Models;
using Classifications.Net.Tests.Helpers;
using ClientModels = Classifications.Net.Client.Models;

namespace Classifications.Net.Tests;

public class MissingBatchFilesIntegrationTests
{
    private readonly AzureBatchAnalyzerService _batchService;

    public MissingBatchFilesIntegrationTests()
    {
        var realParser = new GeminiResponseParserService();
        _batchService = new AzureBatchAnalyzerService(new HttpClient(), realParser);
    }

    [Fact]
    public void ParseThenDetect_AllFilesPresent_NoMissing()
    {
        var builder = new BatchTestDataBuilder(5);
        var sharedFileMap = builder.BuildSharedFileMap();
        var clientFileMap = builder.BuildClientFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        // Parse through real service
        var (results, errors) = _batchService.ParseBatchResults(batchResponse, sharedFileMap);

        // Detect missing via extracted helper
        var missing = MissingBatchFilesDetector.Detect(clientFileMap, results, errors);

        Assert.Equal(5, results.Count);
        Assert.Empty(errors);
        Assert.Empty(missing);
    }

    [Fact]
    public void ParseThenDetect_MixedSuccessErrorsMissing_DetectsCorrectly()
    {
        // 10 files total: 6 succeed, 2 error, 2 missing
        var fullBuilder = new BatchTestDataBuilder(10);
        var sharedFileMap = fullBuilder.BuildSharedFileMap();
        var clientFileMap = fullBuilder.BuildClientFileMap();

        var responseBuilder = new BatchTestDataBuilder(10)
            .MoveToErrors("file-4", "file-7")
            .RemoveResults("file-6", "file-9");
        var batchResponse = responseBuilder.BuildBatchResultsResponse();

        // Parse through real service
        var (results, errors) = _batchService.ParseBatchResults(batchResponse, sharedFileMap);

        // Detect missing via extracted helper
        var missing = MissingBatchFilesDetector.Detect(clientFileMap, results, errors);

        // 6 files parsed successfully
        Assert.Equal(6, results.Count);
        // 2 batch errors
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.FileId == "file-4");
        Assert.Contains(errors, e => e.FileId == "file-7");
        // 2 missing files
        Assert.Equal(2, missing.Count);
        Assert.Contains(missing, f => f.Id == "file-6");
        Assert.Contains(missing, f => f.Id == "file-9");
    }
}
