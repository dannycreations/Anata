using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Anata.Core;

namespace Anata.Tests;

internal static class ScreenFixtures
{
    private static readonly JsonElement Registry = LoadRegistry();

    public static IEnumerable<JsonElement> ValuedEntries(string category)
    {
        IEnumerable<JsonElement> entries = Registry.TryGetProperty(category, out var found)
            ? found.EnumerateArray()
            : [];
        return entries.Where(entry =>
            entry.TryGetProperty("Value", out var value) && value.ValueKind == JsonValueKind.Number
        );
    }

    public static ImageFrame Load(string category, string image, string field) =>
        LoadPng(Path.Combine(Directory(category), $"{image}-{field}.png"));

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

    private static string Directory(string category) =>
        Path.Combine(AppContext.BaseDirectory, "Screen", "Fixtures", category);

    private static JsonElement LoadRegistry()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Screen", "Fixtures", "registry.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }
}
