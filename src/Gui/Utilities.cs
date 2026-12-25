using System.Diagnostics;

namespace Anata.Gui;

internal static class Utilities
{
    public static bool TryOpen(string? path, string what, out string error)
    {
        if (path is null)
        {
            error = "";
            return false;
        }

        try
        {
            Directory.CreateDirectory(path);
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not open the {what}: {ex.Message}";
            return false;
        }
    }
}
