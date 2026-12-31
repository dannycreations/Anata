using System.Globalization;
using System.Text.RegularExpressions;
using Anata.Core;

namespace Anata.Csv;

internal static partial class CsvAttackParser
{
    private const int MaxIndexRangeSpan = 10_000;

    [GeneratedRegex(@"^TH\d+(?:/\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TownHallColumnPattern();

    private sealed record TownHallColumn(int FieldIndex, int WordIndex);

    private static readonly HashSet<string> MakeDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        "EXT-INT",
        "INT-EXT",
        "IGNORE",
    };

    private static readonly Dictionary<string, int> HeroTokens = new()
    {
        ["BK"] = CsvHeroDeployment.KingIndex,
        ["AQ"] = CsvHeroDeployment.QueenIndex,
        ["MP"] = CsvHeroDeployment.PrinceIndex,
        ["GW"] = CsvHeroDeployment.WardenIndex,
        ["RC"] = CsvHeroDeployment.ChampionIndex,
        ["DD"] = CsvHeroDeployment.DukeIndex,
    };

    public static CsvAttackScript Parse(
        string path,
        Func<string, (string TroopKey, bool IsTrainable)?> resolveTroop,
        Logger? logger = null
    )
    {
        ArgumentNullException.ThrowIfNull(resolveTroop);
        if (string.IsNullOrWhiteSpace(path))
        {
            return CsvAttackScript.Empty;
        }

        try
        {
            var lines = File.ReadAllLines(path);
            var rows = new string[lines.Length][];
            for (var i = 0; i < lines.Length; i++)
            {
                rows[i] = lines[i].Split('|', StringSplitOptions.TrimEntries);
            }

            var headers = ReadHeaders(rows);
            Dictionary<string, CsvDropPoint> points = new(StringComparer.OrdinalIgnoreCase);
            List<CsvAttackStep> steps = [];
            List<CsvSideRow> sidePassRows = [];
            Dictionary<string, int> train = new(StringComparer.OrdinalIgnoreCase);
            var forcedSideSeen = false;

            for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
            {
                var fields = rows[rowIndex];
                var command = ValueAt(fields, 0).ToUpperInvariant();
                var rowNumber = rowIndex + 1;
                if (!ShouldProcessRow(lines[rowIndex], fields, command, rowNumber, logger))
                {
                    continue;
                }

                switch (command)
                {
                    case "TRAIN":
                        ParseTrainRow(
                            fields,
                            headers.GetValueOrDefault(fields.Length),
                            train,
                            resolveTroop,
                            rowNumber,
                            logger
                        );
                        break;
                    case "MAKE":
                        ParseMakeRow(fields, points, rowNumber, logger);
                        break;
                    case "DROP":
                        var drop = ParseDropRow(fields, rowNumber, logger);
                        if (drop is not null)
                        {
                            steps.Add(new CsvDropStep(drop));
                        }
                        break;
                    case "WAIT":
                        var wait = ParseWaitRow(fields, rowNumber, logger);
                        if (wait is not null)
                        {
                            steps.Add(new CsvWaitStep(wait));
                        }
                        break;
                    case "SIDE":
                        ParseSideRow(fields, sidePassRows, ref forcedSideSeen, rowNumber, logger);
                        break;
                    case "SIDEB":
                        if (!forcedSideSeen)
                        {
                            sidePassRows.Add(new CsvSideRow(TownHallWeight: 0, ForcedSide: null));
                        }
                        else
                        {
                            logger?.Debug(
                                $"CSV row={rowNumber} cmd=SIDEB ignored reason=forcedSideAlreadySet"
                            );
                        }
                        break;
                    case "RECALC":
                        steps.Add(new CsvRecalcStep());
                        break;
                }
            }

            // Derive target flags from the final points map and side plan so overwritten MAKE labels
            // or cancelling/overridden SIDE weights do not leave stale search requirements enabled.
            var sideNeedsTownHall = sidePassRows.Sum(row => (long)row.TownHallWeight) != 0;
            var makeNeedsTownHall = points.Values.Any(point =>
                point.BuildingTarget == CsvBuildingTarget.TownHall
            );
            var needsWall = points.Values.Any(point =>
                point.BuildingTarget
                    is CsvBuildingTarget.ExternalWall
                        or CsvBuildingTarget.InternalWall
            );
            return new CsvAttackScript(
                points,
                steps,
                train,
                [.. sidePassRows],
                sideNeedsTownHall,
                makeNeedsTownHall,
                needsWall
            );
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            logger?.Error($"Failed to parse attack script '{path}'", ex);
            return CsvAttackScript.Empty;
        }
    }

    private static bool ShouldProcessRow(
        string rawLine,
        string[] fields,
        string command,
        int rowNumber,
        Logger? logger
    )
    {
        if (fields.Length < 8)
        {
            var ignoreRow = command != "TRAIN";
            if (!IsExemptMalformedRow(rawLine))
            {
                logger?.Warn(
                    $"CSV row {rowNumber}: expected at least 8 columns (got {fields.Length}); {(ignoreRow ? "skipping row" : "parsing TRAIN row")}"
                );
                logger?.Debug($"cmd='{command}'");
            }

            return !ignoreRow;
        }

        if (command.Length == 0)
        {
            return false;
        }

        if (!IsSettingsCommand(command) && !IsRecognizedDeploymentCommand(command))
        {
            if (command != "NOTE" && command[0] is not (';' or '#' or '\''))
            {
                logger?.Warn($"CSV row {rowNumber}: unknown command '{command}'; skipping");
            }
            return false;
        }

        return true;
    }

    private static void ParseSideRow(
        string[] fields,
        List<CsvSideRow> sidePassRows,
        ref bool forcedSideSeen,
        int rowNumber,
        Logger? logger
    )
    {
        if (forcedSideSeen)
        {
            logger?.Debug($"CSV row={rowNumber} cmd=SIDE ignored reason=forcedSideAlreadySet");
            return;
        }

        var forced = ValueAt(fields, 8);
        var normalizedForced = forced.Length > 0 ? CsvMakeSideResolver.NormalizeSide(forced) : null;
        if (
            normalizedForced is not null
            && CsvMakeSideResolver.ForcedPool(normalizedForced) is not null
        )
        {
            if (sidePassRows.Count > 0)
            {
                logger?.Debug(
                    $"CSV row={rowNumber} cmd=SIDE forcedSide='{normalizedForced}' overrides={sidePassRows.Count}"
                );
            }
            // First forced SIDE row wins regardless of earlier weighted rows.
            forcedSideSeen = true;
            sidePassRows.Clear();
            sidePassRows.Add(new CsvSideRow(TownHallWeight: 0, normalizedForced));
            return;
        }

        sidePassRows.Add(new CsvSideRow(ParseLeadingInteger(ValueAt(fields, 7)), ForcedSide: null));
    }

    private static Dictionary<int, TownHallColumn> ReadHeaders(IEnumerable<string[]> rows)
    {
        Dictionary<int, TownHallColumn> headers = [];
        var thPattern = TownHallColumnPattern();
        foreach (var fields in rows)
        {
            if (headers.ContainsKey(fields.Length))
            {
                continue;
            }

            TownHallColumn? last = null;
            for (var fieldIndex = 0; fieldIndex < fields.Length; fieldIndex++)
            {
                if (!fields[fieldIndex].Contains("TH", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var words = fields[fieldIndex]
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (var wordIndex = 0; wordIndex < words.Length; wordIndex++)
                {
                    var cleaned = words[wordIndex].Trim('_', '-', '.');
                    if (thPattern.IsMatch(cleaned))
                    {
                        last = new TownHallColumn(fieldIndex, wordIndex);
                    }
                }
            }

            if (last is not null)
            {
                headers[fields.Length] = last;
            }
        }

        return headers;
    }

    private static string GetValue(string[] fields, TownHallColumn? column)
    {
        if (column is null || column.FieldIndex >= fields.Length)
        {
            return string.Empty;
        }
        var words = fields[column.FieldIndex]
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return column.WordIndex < words.Length ? words[column.WordIndex] : string.Empty;
    }

    private static bool IsSettingsCommand(string command) =>
        // WMODE, REDLN, DRPLN, CCREQ, and CCSPL are valid CSV settings headers that are
        // intentionally ignored without emitting unknown-command warnings.
        command is "TRAIN" or "WMODE" or "REDLN" or "DRPLN" or "CCREQ" or "CCSPL";

    private static bool IsRecognizedDeploymentCommand(string command) =>
        command is "MAKE" or "DROP" or "WAIT" or "RECALC" or "SIDE" or "SIDEB";

    private static bool IsExemptMalformedRow(string line) =>
        line.StartsWith("NOTE  |", StringComparison.Ordinal)
        || line.StartsWith("      |", StringComparison.Ordinal)
        || string.IsNullOrWhiteSpace(line);

    private static void ParseTrainRow(
        string[] fields,
        TownHallColumn? column,
        Dictionary<string, int> train,
        Func<string, (string TroopKey, bool IsTrainable)?> resolveTroop,
        int rowNumber,
        Logger? logger
    )
    {
        var name = ValueAt(fields, 1);
        var raw = GetValue(fields, column);
        var entry = resolveTroop(name);
        if (entry is not { } troop)
        {
            logger?.Warn($"CSV row {rowNumber}: unrecognized TRAIN troop '{name}'");
            return;
        }

        var count = ParseLeadingInteger(raw);
        if (count <= 0)
        {
            if (raw.Length > 0 && raw != "0")
            {
                logger?.Warn($"CSV row {rowNumber}: invalid TRAIN quantity '{raw}' for '{name}'");
            }

            return;
        }

        if (troop.IsTrainable)
        {
            train[troop.TroopKey] = count;
        }
    }

    private static void ParseMakeRow(
        string[] fields,
        Dictionary<string, CsvDropPoint> points,
        int rowNumber,
        Logger? logger
    )
    {
        var label = ValueAt(fields, 1);
        var side = ValueAt(fields, 2);
        var direction = ValueAt(fields, 5);
        if (!CsvMakeSideResolver.IsValidSide(side))
        {
            logger?.Warn(
                $"CSV row {rowNumber}: invalid MAKE side '{side}' for '{label}'; skipping"
            );
            return;
        }

        if (!IsVectorLabel(label))
        {
            logger?.Warn($"CSV row {rowNumber}: invalid MAKE label '{label}'; skipping");
            return;
        }

        if (!MakeDirections.Contains(direction))
        {
            logger?.Warn(
                $"CSV row {rowNumber}: invalid MAKE direction '{direction}' for '{label}'; skipping"
            );
            return;
        }

        var targetName = ValueAt(fields, 8);
        var target = CsvBuildingTarget.None;
        if (targetName.Length > 0)
        {
            target =
                targetName.Equals("TOWNHALL", StringComparison.OrdinalIgnoreCase)
                    ? CsvBuildingTarget.TownHall
                : targetName.Equals("EX-WALL", StringComparison.OrdinalIgnoreCase)
                    ? CsvBuildingTarget.ExternalWall
                : targetName.Equals("IN-WALL", StringComparison.OrdinalIgnoreCase)
                    ? CsvBuildingTarget.InternalWall
                : CsvBuildingTarget.None;
            if (target == CsvBuildingTarget.None)
            {
                logger?.Warn(
                    $"CSV row {rowNumber}: unknown MAKE target '{targetName}' for '{label}'; ignoring target"
                );
            }
        }

        var count = ParseInt(ValueAt(fields, 3), 1);
        if (target != CsvBuildingTarget.None && count is not (1 or 5))
        {
            logger?.Warn(
                $"CSV row {rowNumber}: unsupported count {count} for MAKE target '{target}' ('{label}'); skipping"
            );
            logger?.Debug("expectedCount='1|5'");
            return;
        }

        if (points.TryGetValue(label, out var previousPoint))
        {
            logger?.Debug(
                $"CSV row={rowNumber} cmd=MAKE overwriting label='{label}' prevRow={previousPoint.RowNumber} prevTarget={previousPoint.BuildingTarget}"
            );
        }

        points[label] = new CsvDropPoint(
            side,
            count,
            ParseInt(ValueAt(fields, 4), 0),
            direction,
            ParseOptionalInt(ValueAt(fields, 6)),
            ParseOptionalInt(ValueAt(fields, 7)),
            target,
            rowNumber
        );
    }

    private static bool IsVectorLabel(string label)
    {
        if (string.Equals(label, "RANDOM", StringComparison.Ordinal))
        {
            return true;
        }

        if (label.Length == 0 || (label.Length & 1) == 0)
        {
            return false;
        }

        for (var i = 0; i < label.Length; i++)
        {
            var expectedLetter = (i & 1) == 0;
            if (expectedLetter ? label[i] is not (>= 'A' and <= 'Z') : label[i] != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static CsvDropAction? ParseDropRow(string[] fields, int rowNumber, Logger? logger)
    {
        var pointLabel = ValueAt(fields, 1);
        if (pointLabel.Length == 0)
        {
            return null;
        }

        var indexField = ValueAt(fields, 2);
        var action = CsvDropAction.Create(
            pointLabel,
            indexField,
            ValueAt(fields, 3),
            ValueAt(fields, 4),
            ValueAt(fields, 5),
            ValueAt(fields, 6),
            ValueAt(fields, 7)
        );
        if (action.Indexes.Count == 0)
        {
            logger?.Warn(
                $"CSV row {rowNumber}: invalid DROP indexes '{indexField}' for '{pointLabel}'; skipping"
            );
            return null;
        }

        return action;
    }

    private static CsvWaitAction? ParseWaitRow(string[] fields, int rowNumber, Logger? logger)
    {
        var rawDuration = ValueAt(fields, 1);
        if (TryParseRange(rawDuration, out var min, out var max))
        {
            return new CsvWaitAction(min, max, ParseWaitBreakConditions(ValueAt(fields, 2)));
        }

        logger?.Warn($"CSV row {rowNumber}: invalid WAIT duration '{rawDuration}'; skipping");
        return null;
    }

    private static CsvWaitBreakConditions ParseWaitBreakConditions(string value2)
    {
        if (string.IsNullOrWhiteSpace(value2))
        {
            return CsvWaitBreakConditions.None;
        }

        var normalized = string.Concat(value2.Where(character => !char.IsWhiteSpace(character)))
            .ToUpperInvariant();

        var immediate = true;
        var townHall = false;
        var siege = false;
        var townHallAndSiege = false;
        var fiftyPercent = false;
        var queenAndKing = false;
        var heroActivationMask = 0;
        foreach (var parameter in normalized.Split(','))
        {
            switch (parameter)
            {
                case "TH":
                    immediate = false;
                    townHall = true;
                    break;
                case "SIEGE":
                    siege = true;
                    break;
                case "TH+SIEGE":
                    immediate = false;
                    townHallAndSiege = true;
                    break;
                case "50%":
                    immediate = false;
                    fiftyPercent = true;
                    break;
                case var token when HeroTokens.TryGetValue(token, out var heroIndex):
                    heroActivationMask |= 1 << heroIndex;
                    break;
                case "AQ+BK":
                case "BK+AQ":
                    queenAndKing = true;
                    break;
            }
        }

        return new CsvWaitBreakConditions(
            immediate,
            townHall,
            siege,
            townHallAndSiege,
            fiftyPercent,
            queenAndKing,
            heroActivationMask
        );
    }

    internal static bool TryParseRange(string value, out int min, out int max)
    {
        if (!TryParseNumericRange(value, out min, out max))
        {
            return false;
        }

        if (min <= 0 || max <= 0)
        {
            (min, max) = (1, 1);
        }
        return true;
    }

    internal static bool TryParseDelayRange(string value, out int min, out int max)
    {
        var span = value.AsSpan();
        if (TryParseNumericRange(span, out min, out max))
        {
            return true;
        }

        var trimmed = span.Trim();
        if (
            trimmed.Length > 0
            && trimmed[0] == '-'
            && TryParseNumericRange(trimmed[1..], out _, out _)
        )
        {
            min = max = 1;
            return true;
        }

        min = max = 0;
        return false;
    }

    private static bool TryParseDashPair(
        ReadOnlySpan<char> value,
        int dashIndex,
        out int first,
        out int second
    )
    {
        first = 0;
        second = 0;
        var left = value[..dashIndex].Trim();
        var right = value[(dashIndex + 1)..].Trim();
        return !right.Contains('-')
            && int.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out first)
            && int.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out second);
    }

    private static bool TryParseNumericRange(ReadOnlySpan<char> value, out int min, out int max)
    {
        min = 0;
        max = 0;
        var dashIndex = value.IndexOf('-');
        if (dashIndex < 0)
        {
            if (
                !int.TryParse(
                    value.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out min
                )
            )
            {
                return false;
            }
            max = min;
            return true;
        }

        if (!TryParseDashPair(value, dashIndex, out min, out max))
        {
            return false;
        }

        if (min > max)
        {
            (min, max) = (max, min);
        }
        return true;
    }

    private static string ValueAt(string[] fields, int index) =>
        index >= 0 && index < fields.Length ? fields[index] : string.Empty;

    private static int ParseInt(string value, int fallback) => ParseOptionalInt(value) ?? fallback;

    private static int? ParseOptionalInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static int ParseLeadingInteger(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }
        var trimmed = value.AsSpan().Trim();
        var start = trimmed[0] is '+' or '-' ? 1 : 0;
        var end = start;
        while (end < trimmed.Length && char.IsAsciiDigit(trimmed[end]))
        {
            end++;
        }
        if (end == start)
        {
            return 0;
        }
        return int.TryParse(
            trimmed[..end],
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var parsed
        )
            ? parsed
            : 0;
    }

    internal static IReadOnlyList<string> SplitVectors(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }
        return value.Split(
            ['-', ',', ';'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
    }

    internal static IReadOnlyList<int> ParseIndexes(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [1];
        }

        var span = value.AsSpan();
        var dashIndex = span.IndexOf('-');
        if (
            dashIndex >= 0
            && TryParseDashPair(span, dashIndex, out var first, out var last)
            && first > 0
            && last > 0
        )
        {
            var count = Math.Abs((long)last - first) + 1;
            if (count > MaxIndexRangeSpan)
            {
                return [];
            }

            var step = first <= last ? 1 : -1;
            List<int> indexes = new((int)count);
            for (var index = first; ; index += step)
            {
                indexes.Add(index);
                if (index == last)
                {
                    break;
                }
            }

            return indexes;
        }

        if (value.Contains(','))
        {
            var list = value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            );
            List<int> parsed = new(list.Length);
            foreach (var part in list)
            {
                if (
                    int.TryParse(
                        part,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var parsedValue
                    )
                    && parsedValue > 0
                )
                {
                    parsed.Add(parsedValue);
                }
            }
            return parsed;
        }

        return
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var single)
            && single > 0
            ? [single]
            : [];
    }
}
