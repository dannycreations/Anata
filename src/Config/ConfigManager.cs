using System.Text;

namespace Anata.Config;

internal static class ConfigManager
{
    public static AppConfig Load(string path, Action<string>? onWarning = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            return new AppConfig();
        }

        var data = Parse(path);
        var config = new AppConfig();
        foreach (var field in ConfigFields.All)
        {
            if (!TryRead(data, field.IniSection, field.Name, out var raw))
            {
                continue;
            }

            if (ConfigFields.TryParseValue(field.Property.PropertyType, raw, out var parsed))
            {
                field.Property.SetValue(config, parsed);
            }
            else
            {
                onWarning?.Invoke(
                    $"Invalid config value [{field.IniSection}] {field.Name}='{raw}' in '{path}' (expected {field.Property.PropertyType.Name}); using default"
                );
            }
        }

        return config;
    }

    public static bool SaveIfChanged(string path, AppConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(config);

        var rendered = Render(config);
        if (File.Exists(path))
        {
            // An exact byte-for-byte match needs no parse.
            // Semantic comparison still handles hand-edited files (comments, key order, CRLF/LF).
            var existing = File.ReadAllText(path);
            if (
                string.Equals(existing, rendered, StringComparison.Ordinal)
                || MatchesConfigValues(ParseContent(existing), config)
            )
            {
                return false;
            }
        }

        WriteAllTextAtomic(path, rendered);
        return true;
    }

    internal static void WriteAllTextAtomic(string path, string content)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static bool MatchesConfigValues(
        Dictionary<string, Dictionary<string, string>> onDisk,
        AppConfig config
    )
    {
        foreach (var field in ConfigFields.All)
        {
            var formatted = ConfigFields.FormatValue(field.Property.GetValue(config));
            if (
                !TryRead(onDisk, field.IniSection, field.Name, out var diskValue)
                || !string.Equals(diskValue, formatted.Trim(), StringComparison.Ordinal)
            )
            {
                return false;
            }
        }

        return true;
    }

    private static string Render(AppConfig config)
    {
        var builder = new StringBuilder();
        var firstSection = true;
        foreach (var sectionName in ConfigFields.IniSectionOrder)
        {
            if (!firstSection)
            {
                builder.AppendLine();
            }

            firstSection = false;
            builder.Append('[').Append(sectionName).AppendLine("]");
            foreach (var field in ConfigFields.All)
            {
                if (field.IniSection != sectionName)
                {
                    continue;
                }

                builder.Append("; ").AppendLine(field.Comment);
                var value = ConfigFields.FormatValue(field.Property.GetValue(config));
                builder.Append(field.Name).Append('=').AppendLine(value);
            }
        }

        return builder.ToString();
    }

    internal static Dictionary<string, Dictionary<string, string>> Parse(string path) =>
        ParseContent(File.ReadAllText(path));

    private static Dictionary<string, Dictionary<string, string>> ParseContent(string content)
    {
        Dictionary<string, Dictionary<string, string>> sections = new(
            StringComparer.OrdinalIgnoreCase
        );
        Dictionary<string, string>? currentSection = null;

        foreach (var rawLine in content.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is ';' or '#')
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                var sectionName = line[1..^1].Trim().ToString();
                if (sectionName.Length == 0)
                {
                    currentSection = null;
                    continue;
                }

                if (!sections.TryGetValue(sectionName, out currentSection))
                {
                    currentSection = new Dictionary<string, string>(
                        StringComparer.OrdinalIgnoreCase
                    );
                    sections[sectionName] = currentSection;
                }

                continue;
            }

            if (currentSection is null)
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            currentSection[key.ToString()] = line[(separator + 1)..].Trim().ToString();
        }

        return sections;
    }

    private static bool TryRead(
        Dictionary<string, Dictionary<string, string>> data,
        string section,
        string key,
        out string value
    )
    {
        if (data.TryGetValue(section, out var values) && values.TryGetValue(key, out var found))
        {
            value = found;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
