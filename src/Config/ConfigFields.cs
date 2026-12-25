using System.Globalization;
using System.Reflection;

namespace Anata.Config;

internal sealed record ConfigField(
    string Name,
    string IniSection,
    string Label,
    string Comment,
    string Tip,
    bool Browse = false
)
{
    public readonly PropertyInfo Property = typeof(AppConfig).GetProperty(Name)
        ?? throw new InvalidOperationException($"Unknown AppConfig property '{Name}'.");
}

internal static class ConfigFields
{
    public static readonly string[] IniSectionOrder =
    [
        "attack-mode",
        "search-filter",
        "battle-monitor",
        "collectors",
        "emulator",
        "other",
    ];

    public static readonly ConfigField[] All =
    [
        new(
            nameof(AppConfig.BuilderBase),
            "attack-mode",
            "Builder Base attack",
            "Run Builder Base attacks instead of Home Village attacks",
            "Unchecked runs Home Village attacks."
        ),
        new(
            nameof(AppConfig.AttackScriptPath),
            "attack-mode",
            "Attack script (CSV)",
            "Path to the CSV attack script executed during deployment",
            "Path, relative to the root directory (--root or working directory), of the CSV attack script executed during deployment.",
            Browse: true
        ),
        new(
            nameof(AppConfig.LogRetentionDays),
            "other",
            "Log retention (days)",
            "Days a log file is kept before deletion (0 keeps every file)",
            "Days a log file is kept before deletion. 0 keeps every file."
        ),
        new(
            nameof(AppConfig.LogMaxSizeMb),
            "other",
            "Log max size (MB)",
            "Megabytes above which a log file is deleted (0 keeps any size)",
            "Megabytes above which a log file is deleted. 0 keeps any size."
        ),
        new(
            nameof(AppConfig.BattleOptionsMonitoring),
            "battle-monitor",
            "Battle Options popups",
            "Handle the mid-battle and end-of-battle Battle Options popups",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkNoLootEnable),
            "battle-monitor",
            "Stop when loot stops (on)",
            "Stop the battle when loot stops changing (enable)",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkNoLootTime),
            "battle-monitor",
            "No loot change (seconds)",
            "Seconds without loot change before stopping",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkNoResources),
            "battle-monitor",
            "Stop when no loot collected",
            "Stop the battle when no loot is collected",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkOneStar),
            "battle-monitor",
            "Stop after one star",
            "Stop the battle after earning one star",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkTwoStars),
            "battle-monitor",
            "Stop after two stars",
            "Stop the battle after earning two stars",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkPctHigherEnable),
            "battle-monitor",
            "Stop above destruction % (on)",
            "Stop the battle when destruction exceeds the percentage (enable)",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkPctHigherAmt),
            "battle-monitor",
            "Destruction % threshold",
            "Destruction percentage that triggers a stop",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkPctNoChangeEnable),
            "battle-monitor",
            "Stop when % stops rising (on)",
            "Stop the battle when destruction stops increasing (enable)",
            ""
        ),
        new(
            nameof(AppConfig.StopAtkPctNoChangeTime),
            "battle-monitor",
            "% unchanged (seconds)",
            "Seconds without destruction change before stopping",
            ""
        ),
        new(
            nameof(AppConfig.AttackTypeEnable),
            "search-filter",
            "Attack types enabled",
            "Enable each attack type as a per-mode array",
            "Per-mode list, comma separated, for example true,true. One entry per attack type."
        ),
        new(
            nameof(AppConfig.FilterMatchType),
            "search-filter",
            "Filter match type",
            "Filter rule: 1=AND all, 2=OR any, 3=PLUS combine (per mode)",
            "Per-mode list: 1 = AND all filters, 2 = OR any filter, 3 = PLUS combine modes."
        ),
        new(
            nameof(AppConfig.FilterMinGold),
            "search-filter",
            "Min gold",
            "Minimum gold a match must have (per mode)",
            "Per-mode list of minimum gold a found base must have. Empty means no gold filter."
        ),
        new(
            nameof(AppConfig.FilterMinElixir),
            "search-filter",
            "Min elixir",
            "Minimum elixir a match must have (per mode)",
            "Per-mode list of minimum elixir a found base must have. Empty means no elixir filter."
        ),
        new(
            nameof(AppConfig.FilterMinDarkElixir),
            "search-filter",
            "Min dark elixir",
            "Minimum dark elixir a match must have (per mode)",
            "Per-mode list of minimum dark elixir a found base must have. Empty means no dark filter."
        ),
        new(
            nameof(AppConfig.CollectorMatchesMin),
            "collectors",
            "Min collector matches",
            "Minimum collector matches to treat a base as dead",
            "Minimum collector matches to treat a found base as a dead base."
        ),
        new(
            nameof(AppConfig.AdbPath),
            "emulator",
            "adb.exe path",
            "Path to the adb executable",
            ""
        ),
        new(
            nameof(AppConfig.EmulatorPath),
            "emulator",
            "Emulator (.exe path)",
            "Path to the emulator executable",
            ""
        ),
        new(
            nameof(AppConfig.EmulatorInstance),
            "emulator",
            "Emulator instance",
            "Emulator instance used to resolve the ADB port",
            "BlueStacks instance name. Used to resolve the ADB port, and unique per running profile."
        ),
    ];

    public static string FormatValue(object? value) =>
        value switch
        {
            null => "",
            bool flag => flag ? "true" : "false",
            int number => number.ToString(CultureInfo.InvariantCulture),
            string text => text,
            int[] numbers => string.Join(
                ',',
                numbers.Select(number => number.ToString(CultureInfo.InvariantCulture))
            ),
            bool[] flags => string.Join(',', flags.Select(flag => flag ? "true" : "false")),
            _ => value.ToString() ?? "",
        };

    public static bool TryParseValue(Type targetType, string raw, out object? value)
    {
        ArgumentNullException.ThrowIfNull(targetType);
        ArgumentNullException.ThrowIfNull(raw);

        if (targetType == typeof(string))
        {
            value = raw;
            return true;
        }

        if (targetType == typeof(int))
        {
            if (TryParseInt(raw, out var intValue))
            {
                value = intValue;
                return true;
            }

            value = null;
            return false;
        }

        if (targetType == typeof(bool))
        {
            if (bool.TryParse(raw, out var boolValue))
            {
                value = boolValue;
                return true;
            }

            value = null;
            return false;
        }

        if (targetType == typeof(int[]))
        {
            if (TryParseArray<int>(raw, TryParseInt, out var intArray))
            {
                value = intArray;
                return true;
            }

            value = null;
            return false;
        }

        if (targetType == typeof(bool[]))
        {
            if (TryParseArray<bool>(raw, bool.TryParse, out var boolArray))
            {
                value = boolArray;
                return true;
            }

            value = null;
            return false;
        }

        throw new InvalidOperationException($"Unsupported setting type {targetType.Name}.");
    }

    internal static bool TryParseInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private delegate bool TryParseElement<T>(string text, out T value);

    private static bool TryParseArray<T>(string value, TryParseElement<T> tryParse, out T[] result)
    {
        var parts = value.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        result = new T[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!tryParse(parts[i], out result[i]))
            {
                return false;
            }
        }

        return true;
    }
}
