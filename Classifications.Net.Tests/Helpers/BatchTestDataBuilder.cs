using Classifications.Net.Shared.Api;
using Classifications.Net.Shared.Models;
using ClientModels = Classifications.Net.Client.Models;

namespace Classifications.Net.Tests.Helpers;

/// <summary>
/// Builds synthetic batch test data: DriveFile collections, file maps, and GetBatchResultsResponse objects.
/// </summary>
public class BatchTestDataBuilder
{
    private readonly int _fileCount;
    private readonly List<string> _removedResultIds = new();
    private readonly List<string> _errorFileIds = new();

    public BatchTestDataBuilder(int fileCount)
    {
        _fileCount = fileCount;
    }

    /// <summary>
    /// Mark file IDs whose results should be removed (simulating missing files).
    /// </summary>
    public BatchTestDataBuilder RemoveResults(params string[] fileIds)
    {
        _removedResultIds.AddRange(fileIds);
        return this;
    }

    /// <summary>
    /// Move file IDs from results to errors (simulating parse/processing failures).
    /// </summary>
    public BatchTestDataBuilder MoveToErrors(params string[] fileIds)
    {
        _errorFileIds.AddRange(fileIds);
        return this;
    }

    /// <summary>
    /// Build Client-side DriveFile objects with sequential IDs.
    /// </summary>
    public List<ClientModels.DriveFile> BuildClientDriveFiles()
    {
        return Enumerable.Range(1, _fileCount)
            .Select(i => new ClientModels.DriveFile
            {
                Id = $"file-{i}",
                Name = $"document-{i}.pdf",
                MimeType = "application/pdf",
                Size = (i * 1048576).ToString() // i MB each
            })
            .ToList();
    }

    /// <summary>
    /// Build a Client-side file map (FileId → DriveFile).
    /// </summary>
    public Dictionary<string, ClientModels.DriveFile> BuildClientFileMap()
    {
        return BuildClientDriveFiles().ToDictionary(f => f.Id);
    }

    /// <summary>
    /// Build Shared-side DriveFile objects with sequential IDs.
    /// </summary>
    public List<DriveFile> BuildSharedDriveFiles()
    {
        return Enumerable.Range(1, _fileCount)
            .Select(i => new DriveFile
            {
                Id = $"file-{i}",
                Name = $"document-{i}.pdf",
                MimeType = "application/pdf",
                Size = (i * 1048576).ToString()
            })
            .ToList();
    }

    /// <summary>
    /// Build a Shared-side file map (FileId → DriveFile).
    /// </summary>
    public Dictionary<string, DriveFile> BuildSharedFileMap()
    {
        return BuildSharedDriveFiles().ToDictionary(f => f.Id);
    }

    /// <summary>
    /// Build a GetBatchResultsResponse with valid JSON per file,
    /// respecting RemoveResults and MoveToErrors modifications.
    /// </summary>
    public GetBatchResultsResponse BuildBatchResultsResponse()
    {
        var response = new GetBatchResultsResponse
        {
            Success = true,
            BatchId = "batch-test-001"
        };

        var removedSet = new HashSet<string>(_removedResultIds);
        var errorSet = new HashSet<string>(_errorFileIds);

        for (int i = 1; i <= _fileCount; i++)
        {
            var fileId = $"file-{i}";

            if (removedSet.Contains(fileId))
                continue;

            if (errorSet.Contains(fileId))
            {
                response.Errors.Add(new BatchFileError
                {
                    FileId = fileId,
                    FileName = $"document-{i}.pdf",
                    Error = $"Simulated error for {fileId}"
                });
                continue;
            }

            response.Results.Add(new BatchFileResult
            {
                FileId = fileId,
                FileName = $"document-{i}.pdf",
                RawText = BuildSampleJson(i),
                ProcessedAt = DateTime.UtcNow
            });
        }

        return response;
    }

    /// <summary>
    /// Generates a sample valid JSON string for a given file index.
    /// </summary>
    public static string BuildSampleJson(int index)
    {
        return $$"""
            {
                "title": "Document {{index}}",
                "date": "2025-01-{{index:D2}}",
                "class": "Letter"
            }
            """;
    }
}
