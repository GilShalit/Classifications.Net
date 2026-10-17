namespace Classifications.Net.Client.Helpers;

/// <summary>
/// Selects folder names within an inclusive name range.
/// </summary>
public static class FolderRangeHelper
{
    /// <summary>
    /// Returns the names between <paramref name="from"/> and <paramref name="to"/> (inclusive,
    /// case-insensitive ordinal), sorted by name.
    /// </summary>
    public static List<string> SelectInRange(IEnumerable<string> names, string from, string to)
    {
        return names
            .Where(n => string.Compare(n, from, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        string.Compare(n, to, StringComparison.OrdinalIgnoreCase) <= 0)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
