using Classifications.Net.Client.Helpers;
using Classifications.Net.Shared.Models;
using Classifications.Net.Tests.Helpers;
using ClientModels = Classifications.Net.Client.Models;

namespace Classifications.Net.Tests;

public class MissingBatchFilesDetectorTests
{
    [Fact]
    public void Detect_AllFilesReturned_ReturnsEmpty()
    {
        var builder = new BatchTestDataBuilder(5);
        var fileMap = builder.BuildClientFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        var results = batchResponse.Results.Select(r => new DocumentResult
        {
            FileId = r.FileId,
            FileName = r.FileName
        }).ToList();
        var errors = new List<DocumentError>();

        var missing = MissingBatchFilesDetector.Detect(fileMap, results, errors);

        Assert.Empty(missing);
    }

    [Fact]
    public void Detect_SomeFilesMissing_ReturnsMissingFiles()
    {
        var builder = new BatchTestDataBuilder(5)
            .RemoveResults("file-3", "file-5");
        var fileMap = new BatchTestDataBuilder(5).BuildClientFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        var results = batchResponse.Results.Select(r => new DocumentResult
        {
            FileId = r.FileId,
            FileName = r.FileName
        }).ToList();
        var errors = batchResponse.Errors.Select(e => new DocumentError
        {
            FileId = e.FileId,
            FileName = e.FileName
        }).ToList();

        var missing = MissingBatchFilesDetector.Detect(fileMap, results, errors);

        Assert.Equal(2, missing.Count);
        Assert.Contains(missing, f => f.Id == "file-3");
        Assert.Contains(missing, f => f.Id == "file-5");
    }

    [Fact]
    public void Detect_FilesInErrors_NotCountedAsMissing()
    {
        var builder = new BatchTestDataBuilder(4)
            .MoveToErrors("file-2", "file-4");
        var fileMap = new BatchTestDataBuilder(4).BuildClientFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        var results = batchResponse.Results.Select(r => new DocumentResult
        {
            FileId = r.FileId,
            FileName = r.FileName
        }).ToList();
        var errors = batchResponse.Errors.Select(e => new DocumentError
        {
            FileId = e.FileId,
            FileName = e.FileName
        }).ToList();

        var missing = MissingBatchFilesDetector.Detect(fileMap, results, errors);

        Assert.Empty(missing);
    }

    [Fact]
    public void Detect_AllFilesMissing_ReturnsAllFiles()
    {
        var builder = new BatchTestDataBuilder(3)
            .RemoveResults("file-1", "file-2", "file-3");
        var fileMap = new BatchTestDataBuilder(3).BuildClientFileMap();
        var batchResponse = builder.BuildBatchResultsResponse();

        var results = new List<DocumentResult>();
        var errors = new List<DocumentError>();

        var missing = MissingBatchFilesDetector.Detect(fileMap, results, errors);

        Assert.Equal(3, missing.Count);
    }

    [Fact]
    public void Detect_NullFileMap_ReturnsEmpty()
    {
        var results = new List<DocumentResult>
        {
            new() { FileId = "file-1", FileName = "doc.pdf" }
        };
        var errors = new List<DocumentError>();

        var missing = MissingBatchFilesDetector.Detect(null, results, errors);

        Assert.Empty(missing);
    }

    [Fact]
    public void Detect_EmptyFileMap_ReturnsEmpty()
    {
        var fileMap = new Dictionary<string, ClientModels.DriveFile>();
        var results = new List<DocumentResult>
        {
            new() { FileId = "file-1", FileName = "doc.pdf" }
        };
        var errors = new List<DocumentError>();

        var missing = MissingBatchFilesDetector.Detect(fileMap, results, errors);

        Assert.Empty(missing);
    }
}
