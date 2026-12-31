using System.Globalization;
using System.Reflection;

namespace Anata.Config;

internal sealed record ConfigField(
    string Name,
    string IniSection,
    string Label,
    string Comment,
    string Tip = "",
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
            "Attacks Builder Base instead of Home Village. Ignores the CSV script and search filters."
        ),
        new(
            nameof(AppConfig.AttackScriptPath),
            "attack-mode",
            "Attack script (CSV)",
            "Path to the CSV attack script executed during deployment",
            "Absolute path, or relative to --root / working directory. Leave blank to skip troop deployment.",
            Browse: true
        ),
        new(
            nameof(AppConfig.LogRetentionDays),
            "other",
            "Log retention (days)",
            "Days a log file is kept before deletion (0 keeps every file)",
            "Deletes older log files after this many days (today's log is kept). Set to 0 to keep all."
        ),
        new(
            nameof(AppConfig.LogMaxSizeMb),
            "other",
            "Log max size (MB)",
            "Megabytes above which a log file is deleted (0 keeps any size)",
            "Deletes older log files larger than this size (today's log is kept). Set to 0 to disable."
        ),
        new(
            nameof(AppConfig.BattleOptionsMonitoring),
            "battle-monitor",
            "Battle Options popups",
            "Handle the mid-battle and end-of-battle Battle Options popups",
            "Automatically dismisses mid-battle and final Battle Options popups by picking an available reward tile."
        ),
        new(
            nameof(AppConfig.StopAtkNoLootEnable),
            "battle-monitor",
            "Stop when loot stops (on)",
            "Stop the battle when loot stops changing (enable)",
            "Ends the battle after deployment if loot stops changing. Overridden by '% stops rising' when destruction % is readable."
        ),
        new(
            nameof(AppConfig.StopAtkNoLootTime),
            "battle-monitor",
            "No loot change (seconds)",
            "Seconds without loot change before stopping",
            "Seconds with no loot change before ending the battle. Set to 0 to disable."
        ),
        new(
            nameof(AppConfig.StopAtkNoResources),
            "battle-monitor",
            "Stop when no loot collected",
            "Stop the battle when no loot is collected",
            "Ends the battle when remaining enemy gold, elixir, and dark elixir (if present) all hit 0."
        ),
        new(
            nameof(AppConfig.StopAtkOneStar),
            "battle-monitor",
            "Stop after one star",
            "Stop the battle after earning one star"
        ),
        new(
            nameof(AppConfig.StopAtkTwoStars),
            "battle-monitor",
            "Stop after two stars",
            "Stop the battle after earning two stars"
        ),
        new(
            nameof(AppConfig.StopAtkPctHigherEnable),
            "battle-monitor",
            "Stop above destruction % (on)",
            "Stop the battle when destruction exceeds the percentage (enable)",
            "Ends the battle once destruction is strictly above the threshold (e.g. 50 stops at 51%)."
        ),
        new(
            nameof(AppConfig.StopAtkPctHigherAmt),
            "battle-monitor",
            "Destruction % threshold",
            "Destruction percentage that triggers a stop"
        ),
        new(
            nameof(AppConfig.StopAtkPctNoChangeEnable),
            "battle-monitor",
            "Stop when % stops rising (on)",
            "Stop the battle when destruction stops increasing (enable)",
            "Ends the battle after deployment if destruction % stops changing. Overrides 'Stop when loot stops' when % is readable."
        ),
        new(
            nameof(AppConfig.StopAtkPctNoChangeTime),
            "battle-monitor",
            "% unchanged (seconds)",
            "Seconds without destruction change before stopping",
            "Seconds with no destruction % change before ending the battle. Set to 0 to disable."
        ),
        new(
            nameof(AppConfig.AttackTypeEnable),
            "search-filter",
            "Attack types enabled",
            "Enable each attack type as a per-mode array",
            "Enable searching for this base type. At least one must be enabled for Home Village attacks."
        ),
        new(
            nameof(AppConfig.FilterMatchType),
            "search-filter",
            "Filter match type",
            "Filter rule: 1=AND all, 2=OR any, 3=PLUS combine (per mode)",
            "AND: meet all minimums > 0. OR: meet any minimum > 0. PLUS: gold + elixir meets their combined minimum (ignores dark elixir). All 0s never match."
        ),
        new(
            nameof(AppConfig.FilterMinGold),
            "search-filter",
            "Min gold",
            "Minimum gold a match must have (per mode)",
            "Minimum gold to match. Set to 0 to ignore (adds 0 in PLUS mode)."
        ),
        new(
            nameof(AppConfig.FilterMinElixir),
            "search-filter",
            "Min elixir",
            "Minimum elixir a match must have (per mode)",
            "Minimum elixir to match. Set to 0 to ignore (adds 0 in PLUS mode)."
        ),
        new(
            nameof(AppConfig.FilterMinDarkElixir),
            "search-filter",
            "Min dark elixir",
            "Minimum dark elixir a match must have (per mode)",
            "Minimum dark elixir to match. Set to 0 to ignore; unused in PLUS mode."
        ),
        new(
            nameof(AppConfig.CollectorMatchesMin),
            "collectors",
            "Min collector matches",
            "Minimum collector matches to treat a base as dead",
            "Full elixir collectors needed to treat a base as Dead Base. Values below 1 are treated as 1."
        ),
        new(nameof(AppConfig.AdbPath), "emulator", "adb.exe path", "Path to the adb executable"),
        new(
            nameof(AppConfig.EmulatorPath),
            "emulator",
            "Emulator (.exe path)",
            "Path to the emulator executable"
        ),
        new(
            nameof(AppConfig.EmulatorInstance),
            "emulator",
            "Emulator instance",
            "Emulator instance used to resolve the ADB port",
            "BlueStacks instance name (e.g. Pie64) used to look up its ADB port. Each running profile needs its own instance."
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
