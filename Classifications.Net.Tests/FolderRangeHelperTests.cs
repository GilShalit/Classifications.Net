using Classifications.Net.Client.Helpers;

namespace Classifications.Net.Tests;

public class FolderRangeHelperTests
{
    private static readonly string[] Folders = ["B001", "B002", "B003", "B010", "B017", "B018", "Archive"];

    [Fact]
    public void SelectInRange_IncludesBothBounds()
    {
        var result = FolderRangeHelper.SelectInRange(Folders, "B003", "B017");

        Assert.Equal(["B003", "B010", "B017"], result);
    }

    [Fact]
    public void SelectInRange_IgnoresCase()
    {
        var result = FolderRangeHelper.SelectInRange(Folders, "b003", "b017");

        Assert.Equal(["B003", "B010", "B017"], result);
    }

    [Fact]
    public void SelectInRange_ExcludesNamesOutsideRange()
    {
        var result = FolderRangeHelper.SelectInRange(Folders, "B003", "B017");

        Assert.DoesNotContain("B002", result);
        Assert.DoesNotContain("B018", result);
        Assert.DoesNotContain("Archive", result);
    }

    [Fact]
    public void SelectInRange_SortsByName()
    {
        var result = FolderRangeHelper.SelectInRange(["B017", "B003", "B010"], "B003", "B017");

        Assert.Equal(["B003", "B010", "B017"], result);
    }

    [Fact]
    public void SelectInRange_NoMatches_ReturnsEmpty()
    {
        var result = FolderRangeHelper.SelectInRange(Folders, "C001", "C999");

        Assert.Empty(result);
    }
}
