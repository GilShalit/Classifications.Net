using Classifications.Net.Client.Helpers;
using Classifications.Net.Shared.Models;
using ClientModels = Classifications.Net.Client.Models;

namespace Classifications.Net.Tests;

public class UnprocessedFilesHelperTests
{
    private static ClientModels.DriveFile File(string id, string? folderPath = null) =>
        new() { Id = id, Name = $"{id}.pdf", FolderPath = folderPath };

    [Fact]
    public void Collect_CombinesMissingAndErrorFiles()
    {
        var result = UnprocessedFilesHelper.Collect([File("a")], [File("b")], null);

        Assert.Equal(["a", "b"], result.Select(f => f.Id));
    }

    [Fact]
    public void Collect_DeduplicatesById()
    {
        var result = UnprocessedFilesHelper.Collect([File("a")], [File("a"), File("b")], null);

        Assert.Equal(["a", "b"], result.Select(f => f.Id));
    }

    [Fact]
    public void Collect_UsesFullFileFromMapForErrorFiles()
    {
        var fileMap = new Dictionary<string, ClientModels.DriveFile> { ["b"] = File("b", "Sub") };

        var result = UnprocessedFilesHelper.Collect(null, [File("b")], fileMap);

        Assert.Equal("Sub", Assert.Single(result).FolderPath);
    }

    [Fact]
    public void Collect_NothingUnprocessed_ReturnsEmpty()
    {
        Assert.Empty(UnprocessedFilesHelper.Collect(null, [], null));
    }

    [Fact]
    public void Remaining_ExcludesFilesWithResults()
    {
        var results = new List<DocumentResult> { new() { FileId = "a" } };

        var remaining = UnprocessedFilesHelper.Remaining([File("a"), File("b")], results);

        Assert.Equal("b", Assert.Single(remaining).Id);
    }
}
