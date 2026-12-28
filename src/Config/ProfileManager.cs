namespace Anata.Config;

internal static class ProfileManager
{
    private const string DefaultRoot = "Profiles";

    public const string ConfigFileName = "config.ini";

    private const string RegistryFileName = "profile.ini";

    public const string LogsDirectoryName = "Logs";

    public const string CapturesDirectoryName = "Captures";

    private const string DefaultProfileName = "default";

    private const string RegistrySection = "general";

    private const string RegistryKey = "DefaultProfile";

    private static readonly HashSet<string> ReservedDeviceNames = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "CON",
        "PRN",
        "AUX",
        "NUL",
        "COM1",
        "COM2",
        "COM3",
        "COM4",
        "COM5",
        "COM6",
        "COM7",
        "COM8",
        "COM9",
        "LPT1",
        "LPT2",
        "LPT3",
        "LPT4",
        "LPT5",
        "LPT6",
        "LPT7",
        "LPT8",
        "LPT9",
    };

    private static string Root => Path.Combine(AppConfig.RootDirectory, DefaultRoot);

    public static (AppConfig Config, string Directory) Load(
        string? profileName,
        bool updateDefaultProfile = true,
        Action<string>? onWarning = null
    )
    {
        var explicitlyRequested = !string.IsNullOrWhiteSpace(profileName);
        var name = SanitizeName(explicitlyRequested ? profileName : ReadDefaultProfile());
        var directory = Path.Combine(Root, name);
        var configPath = Path.Combine(directory, ConfigFileName);

        if (explicitlyRequested && updateDefaultProfile)
        {
            WriteDefaultProfile(name);
        }

        if (!File.Exists(configPath))
        {
            AppConfig defaultConfig = new();
            ConfigManager.SaveIfChanged(configPath, defaultConfig);
            return (defaultConfig, directory);
        }

        return (ConfigManager.Load(configPath, onWarning), directory);
    }

    internal static string DirectoryFor(string? profileName) =>
        Path.Combine(Root, SanitizeName(profileName));

    internal static IReadOnlyList<string> ListProfiles()
    {
        var root = Root;
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Directory
            .EnumerateDirectories(root)
            .Select(Path.GetFileName)
            .Where(name =>
                !string.IsNullOrEmpty(name) && File.Exists(Path.Combine(root, name, ConfigFileName))
            )
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
    }

    internal static string SanitizeName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed is "." or "..")
        {
            return DefaultProfileName;
        }

        Span<char> buffer =
            trimmed.Length <= 256 ? stackalloc char[trimmed.Length] : new char[trimmed.Length];
        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            buffer[i] =
                ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'
                || char.IsControl(ch)
                    ? '_'
                    : ch;
        }

        var sanitized = new string(buffer)
            .Replace("..", "_", StringComparison.Ordinal)
            .Trim('.', ' ');
        if (sanitized.Length == 0)
        {
            return DefaultProfileName;
        }

        return IsReservedDeviceName(sanitized) ? $"_{sanitized}" : sanitized;
    }

    private static bool IsReservedDeviceName(string name)
    {
        var dotIndex = name.IndexOf('.');
        var stem = (dotIndex >= 0 ? name[..dotIndex] : name).TrimEnd(' ');
        return ReservedDeviceNames.Contains(stem);
    }

    private static string? ReadDefaultProfile()
    {
        var path = Path.Combine(Root, RegistryFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        var sections = ConfigManager.Parse(path);
        return
            sections.TryGetValue(RegistrySection, out var general)
            && general.TryGetValue(RegistryKey, out var name)
            ? name
            : null;
    }

    private static void WriteDefaultProfile(string name)
    {
        var path = Path.Combine(Root, RegistryFileName);
        ConfigManager.WriteAllTextAtomic(
            path,
            $"[{RegistrySection}]{Environment.NewLine}{RegistryKey}={name}{Environment.NewLine}"
        );
    }
}
