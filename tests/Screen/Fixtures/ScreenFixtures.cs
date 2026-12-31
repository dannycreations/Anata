using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Anata.Core;

namespace Anata.Tests;

internal sealed record FixtureEntry(string Folder, string FileName, string Label, string Expected)
{
    public ImageFrame Load() =>
        ScreenFixtures.LoadPng(Path.Combine(ScreenFixtures.FixturesRoot, Folder, FileName));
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

    public static FixtureEntry Find(Func<FixtureEntry, bool> predicate) =>
        ValuedEntries().Single(predicate);

    public static ImageFrame Load(Func<FixtureEntry, bool> predicate) => Find(predicate).Load();

    internal static ImageFrame LoadPng(string path)
    {
        using var bitmap = new Bitmap(path);
        var width = bitmap.Width;
        var height = bitmap.Height;
        var rowBytes = width * 4;
        var rgba = new byte[rowBytes * height];
        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb
        );
        try
        {
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(data.Scan0, rgba, 0, rgba.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(
                        IntPtr.Add(data.Scan0, y * data.Stride),
                        rgba,
                        y * rowBytes,
                        rowBytes
                    );
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        for (var offset = 0; offset < rgba.Length; offset += 4)
        {
            (rgba[offset], rgba[offset + 2]) = (rgba[offset + 2], rgba[offset]);
        }
        return new ImageFrame(rgba, width, height);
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
