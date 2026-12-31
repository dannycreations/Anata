using System.Drawing;
using Anata.Core;

namespace Anata.Tests;

internal sealed record FixtureEntry(string Folder, string FileName, string Label, string Expected)
{
    public ImageFrame Load()
    {
        using var bitmap = new Bitmap(Path.Combine(ScreenFixtures.FixturesRoot, Folder, FileName));
        return ImageFrame.FromBitmap(bitmap);
    }
}

internal static class ScreenFixtures
{
    public static IReadOnlyList<FixtureEntry> ValuedEntries()
    {
        var root = FixturesRoot;
        return Directory
            .GetFiles(root, "*.png", SearchOption.AllDirectories)
            .Select(path => new
            {
                Folder = Path.GetRelativePath(root, Path.GetDirectoryName(path)!),
                Stem = Path.GetFileNameWithoutExtension(path),
            })
            .Select(item => Parse(item.Folder, item.Stem))
            .OrderBy(entry => entry.Folder, StringComparer.Ordinal)
            .ThenBy(entry => entry.Label, StringComparer.Ordinal)
            .ToArray();
    }

    internal static FixtureEntry Parse(string folder, string stem)
    {
        var separator = stem.LastIndexOf('_');
        if (separator <= 0 || separator == stem.Length - 1)
        {
            throw new FormatException($"Fixture '{stem}' must use '<label>_<value>' naming.");
        }

        var label = stem[..separator];
        var expected = stem[(separator + 1)..];

        return new FixtureEntry(folder, stem + ".png", label, expected);
    }

    internal static string FixturesRoot =>
        Path.Combine(AppContext.BaseDirectory, "Screen", "Fixtures");
}
