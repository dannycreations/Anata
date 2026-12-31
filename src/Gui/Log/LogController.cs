using System.Globalization;
using System.Text;
using Anata.Config;
using Anata.Core;
using Anata.Gui.Profile;
using Anata.Workflow;

namespace Anata.Gui.Log;

internal enum LogLevelFilter
{
    All,
    Debug,
    Info,
    Warn,
    Error,
}

internal static class LogFilter
{
    public static readonly string[] Options = ["ALL", "DEBUG", "INFO", "WARN", "ERROR"];

    public static LogLevelFilter Parse(string? text)
    {
        var trimmed = text.AsSpan().Trim();
        if (trimmed.Equals("DEBUG", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevelFilter.Debug;
        }

        if (trimmed.Equals("INFO", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevelFilter.Info;
        }

        if (trimmed.Equals("WARN", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevelFilter.Warn;
        }

        if (trimmed.Equals("ERROR", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevelFilter.Error;
        }

        return LogLevelFilter.All;
    }

    public static bool Matches(LogLevelFilter filter, LogLevelFilter? entryLevel) =>
        filter == LogLevelFilter.All || entryLevel == filter;
}

internal static class LogEntryParser
{
    public static LogLevelFilter? ParseLevel(string? line)
    {
        // Expected format from Logger.FormatEntry: "HH:mm:ss.fff LEVEL message"
        if (
            line is not { Length: >= 17 }
            || !char.IsAsciiDigit(line[0])
            || !char.IsAsciiDigit(line[1])
            || line[2] != ':'
            || !char.IsAsciiDigit(line[3])
            || !char.IsAsciiDigit(line[4])
            || line[5] != ':'
            || !char.IsAsciiDigit(line[6])
            || !char.IsAsciiDigit(line[7])
            || line[8] != '.'
            || !char.IsAsciiDigit(line[9])
            || !char.IsAsciiDigit(line[10])
            || !char.IsAsciiDigit(line[11])
            || line[12] != ' '
        )
        {
            return null;
        }

        var end = 13;
        while (end < line.Length && line[end] is not (' ' or '\r' or '\n'))
        {
            end++;
        }

        return line.AsSpan(13, end - 13) switch
        {
            "DEBUG" => LogLevelFilter.Debug,
            "INFO" => LogLevelFilter.Info,
            "WARN" => LogLevelFilter.Warn,
            "ERROR" => LogLevelFilter.Error,
            _ => null,
        };
    }
}

internal static class AttackLogFormatter
{
    private const string Title = " ATTACK LOG ";

    private static readonly string[] Headers =
    [
        "#",
        "TIME",
        "MODE",
        "GOLD",
        "ELIXIR",
        "DE",
        "*",
        "%",
        "G & E",
        "DE",
    ];

    internal const int MinWidth = 74;

    public static string Format(IReadOnlyList<AttackLogEntry> entries, int targetWidth)
    {
        var columnCount = Headers.Length;
        var widths = new int[columnCount];
        for (var col = 0; col < columnCount; col++)
        {
            widths[col] = Headers[col].Length;
        }

        var rows = new List<string[]>(entries.Count);
        foreach (var entry in entries)
        {
            var cells = ToCells(entry);
            rows.Add(cells);
            for (var col = 0; col < columnCount; col++)
            {
                if (cells[col].Length > widths[col])
                {
                    widths[col] = cells[col].Length;
                }
            }
        }

        var contentWidth = 0;
        for (var col = 0; col < columnCount; col++)
        {
            contentWidth += widths[col];
        }

        // Reserve '|' around every column and at least one space on each side of every cell.
        var borderCount = columnCount + 1;
        var minPadding = columnCount * 2;
        var extraSpace = Math.Max(0, targetWidth - (contentWidth + borderCount + minPadding));
        var baseExtra = extraSpace / columnCount;
        var remainder = extraSpace % columnCount;
        var lineWidth = borderCount;
        for (var col = 0; col < columnCount; col++)
        {
            widths[col] += 2 + baseExtra + (col < remainder ? 1 : 0);
            lineWidth += widths[col];
        }

        var builder = new StringBuilder(
            (rows.Count + 2) * (lineWidth + Environment.NewLine.Length)
        );
        AppendBanner(builder, lineWidth);
        AppendRow(builder, Headers, widths);
        foreach (var row in rows)
        {
            AppendRow(builder, row, widths);
        }

        return builder.ToString();
    }

    private static string[] ToCells(AttackLogEntry entry)
    {
        var report = entry.Report;
        var baseType = entry.BaseMode switch
        {
            MatchMode.LiveBase => "LB",
            MatchMode.DeadBase => "DB",
            _ => "-",
        };
        var bonusGoldAndElixir = (report.BonusGold, report.BonusElixir) switch
        {
            (null, null) => "-",
            ({ } bg, { } be) when bg == be => FormatBonusAmount(bg),
            (var bg, var be) => $"{FormatBonusAmount(bg)}/{FormatBonusAmount(be)}",
        };
        return
        [
            entry.Index.ToString(CultureInfo.InvariantCulture),
            entry.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            baseType,
            VillageResources.FormatAmount(report.Gold),
            VillageResources.FormatAmount(report.Elixir),
            VillageResources.FormatAmount(report.DarkElixir),
            report.Stars.ToString(CultureInfo.InvariantCulture),
            report.Damage is { } damage
                ? string.Create(CultureInfo.InvariantCulture, $"{damage}%")
                : "-",
            bonusGoldAndElixir,
            FormatBonusAmount(report.BonusDarkElixir),
        ];
    }

    private static string FormatBonusAmount(long? value)
    {
        if (value is not { } amount)
        {
            return "-";
        }

        if (amount < 1000)
        {
            return amount.ToString("N0", CultureInfo.InvariantCulture);
        }

        var thousands = Math.Round(amount / 1000.0, 1, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"{thousands:0.#}k");
    }

    private static void AppendBanner(StringBuilder builder, int lineWidth)
    {
        var innerWidth = Math.Max(Title.Length, lineWidth - 2);
        var fill = innerWidth - Title.Length;
        var left = fill / 2;
        var right = fill - left;
        builder
            .Append('|')
            .Append('=', left)
            .Append(Title)
            .Append('=', right)
            .Append('|')
            .AppendLine();
    }

    private static void AppendRow(StringBuilder builder, string[] cells, int[] columnWidths)
    {
        builder.Append('|');
        for (var col = 0; col < cells.Length; col++)
        {
            var cell = cells[col];
            var padding = columnWidths[col] - cell.Length;
            var leftPad = padding / 2;
            var rightPad = padding - leftPad;
            builder.Append(' ', leftPad).Append(cell).Append(' ', rightPad).Append('|');
        }

        builder.AppendLine();
    }
}

internal sealed class LogController
{
    private const int MaxLogLines = 500;
    private const int MaxEntries = 2000;

    private sealed class LogEntry(LogLevelFilter? level, string text)
    {
        public LogLevelFilter? Level { get; } = level;
        public string Text { get; set; } = text;
    }

    private readonly Lock _gate = new();
    private readonly Queue<LogEntry> _entries = [];
    private readonly Func<string?> _getSelectedProfile;
    private readonly Action<string> _appendLine;
    private readonly Action<IReadOnlyList<string>> _setLines;
    private readonly Action _clearView;
    private readonly Action _attackLogChanged;

    private LogEntry? _lastEntry;
    private LogLevelFilter _level = LogLevelFilter.All;
    private ProfileSession? _currentSession;

    public LogController(
        Func<string?> getSelectedProfile,
        Action<string> appendLine,
        Action<IReadOnlyList<string>> setLines,
        Action clearView,
        Action attackLogChanged
    )
    {
        _getSelectedProfile = getSelectedProfile;
        _appendLine = appendLine;
        _setLines = setLines;
        _clearView = clearView;
        _attackLogChanged = attackLogChanged;
    }

    public IReadOnlyList<AttackLogEntry> SnapshotAttacks()
    {
        ProfileSession? session;
        lock (_gate)
        {
            session = _currentSession;
        }

        return session?.SnapshotAttacks() ?? [];
    }

    public void ShowFor(ProfileSession? session)
    {
        Detach();
        if (session is null)
        {
            lock (_gate)
            {
                _entries.Clear();
                _lastEntry = null;
            }

            _setLines([]);
            _attackLogChanged();
            return;
        }

        var buffered = session.SnapshotLines();
        // Keep an intentionally cleared buffer empty while the profile is still running
        // so switching tabs/profiles does not reload prior cycles from disk.
        var sourceLines =
            buffered.Count > 0 || session.IsRunning
                ? buffered
                : ReadTodaysLogTail(session.Directory);

        IReadOnlyList<string> filtered;
        lock (_gate)
        {
            _currentSession = session;
            _entries.Clear();
            _lastEntry = null;
            foreach (var line in sourceLines)
            {
                AddEntryLocked(line);
            }

            filtered = FilterEntriesLocked();
        }

        _setLines(filtered);
        session.LineReceived += OnSessionLine;
        session.CycleReturnedHome += OnCycleReturnedHome;
        session.AttackLogged += OnSessionAttackLogged;
        _attackLogChanged();
    }

    public void SetLevel(LogLevelFilter level)
    {
        IReadOnlyList<string> filtered;
        lock (_gate)
        {
            _level = level;
            filtered = FilterEntriesLocked();
        }

        _setLines(filtered);
    }

    public void ClearView()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lastEntry = null;
        }

        _clearView();
    }

    public void AppendWarnings(IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
        {
            AppendEntry(Logger.FormatEntry("WARN", warning), expectedSession: null);
        }
    }

    public bool TryOpenLogFolder(out string error)
    {
        ProfileSession? session;
        lock (_gate)
        {
            session = _currentSession;
        }

        var directory = session?.Directory
            ?? (_getSelectedProfile() is { } name ? ProfileManager.DirectoryFor(name) : null);
        return Utilities.TryOpen(
            directory is { } profileDirectory
                ? Path.Combine(profileDirectory, ProfileManager.LogsDirectoryName)
                : null,
            "log folder",
            out error
        );
    }

    public void Detach()
    {
        ProfileSession? session;
        lock (_gate)
        {
            session = _currentSession;
            _currentSession = null;
        }

        if (session is null)
        {
            return;
        }

        session.LineReceived -= OnSessionLine;
        session.CycleReturnedHome -= OnCycleReturnedHome;
        session.AttackLogged -= OnSessionAttackLogged;
    }

    private void AppendEntry(string line, ProfileSession? expectedSession)
    {
        bool shouldAppend;
        lock (_gate)
        {
            if (expectedSession is not null && !ReferenceEquals(_currentSession, expectedSession))
            {
                return;
            }

            shouldAppend = AddEntryLocked(line);
        }

        if (shouldAppend)
        {
            _appendLine(line);
        }
    }

    private bool AddEntryLocked(string line)
    {
        if (LogEntryParser.ParseLevel(line) is { } level)
        {
            EnqueueLocked(new LogEntry(level, line));
            return LogFilter.Matches(_level, level);
        }

        if (_lastEntry is not null)
        {
            _lastEntry.Text = string.Concat(_lastEntry.Text, Environment.NewLine, line);
            return LogFilter.Matches(_level, _lastEntry.Level);
        }

        EnqueueLocked(new LogEntry(level: null, line));
        return _level == LogLevelFilter.All;
    }

    private void EnqueueLocked(LogEntry entry)
    {
        _entries.Enqueue(entry);
        _lastEntry = entry;
        while (_entries.Count > MaxEntries)
        {
            _entries.Dequeue();
        }
    }

    private List<string> FilterEntriesLocked()
    {
        List<string> lines = new(_entries.Count);
        foreach (var entry in _entries)
        {
            if (LogFilter.Matches(_level, entry.Level))
            {
                lines.Add(entry.Text);
            }
        }

        return lines;
    }

    private void OnSessionLine(ProfileSession session, string line) => AppendEntry(line, session);

    private void OnSessionAttackLogged(ProfileSession session, AttackLogEntry _)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_currentSession, session))
            {
                return;
            }
        }

        _attackLogChanged();
    }

    private void OnCycleReturnedHome(ProfileSession session)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_currentSession, session))
            {
                return;
            }

            _entries.Clear();
            _lastEntry = null;
        }

        _clearView();
    }

    private static IReadOnlyList<string> ReadTodaysLogTail(string profileDirectory)
    {
        const int ChunkSize = 8192;

        var logDirectory = Path.Combine(profileDirectory, ProfileManager.LogsDirectoryName);
        var fileName = Logger.FileNameFor(DateOnly.FromDateTime(DateTime.Today));
        var path = Path.Combine(logDirectory, fileName);
        if (!File.Exists(path))
        {
            return
            [
                Logger.FormatEntry(
                    "INFO",
                    "No log file for today yet. Start this profile to create one."
                ),
            ];
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite
            );
            var fileLength = stream.Length;
            if (fileLength == 0)
            {
                return [];
            }

            // Scan backward by ASCII '\n' (never part of a multi-byte UTF-8 sequence)
            // so reading a large log file only decodes the tail.
            var position = fileLength;
            var newlineCount = 0;
            var skipTrailingNewline = true;
            var startOffset = 0L;
            var buffer = new byte[ChunkSize];

            while (position > 0 && startOffset == 0)
            {
                var readLength = (int)Math.Min(ChunkSize, position);
                position -= readLength;
                stream.Position = position;
                stream.ReadExactly(buffer.AsSpan(0, readLength));

                for (var i = readLength - 1; i >= 0; i--)
                {
                    if (buffer[i] != (byte)'\n')
                    {
                        skipTrailingNewline = false;
                        continue;
                    }

                    if (skipTrailingNewline)
                    {
                        skipTrailingNewline = false;
                        continue;
                    }

                    newlineCount++;
                    if (newlineCount == MaxLogLines)
                    {
                        startOffset = position + i + 1;
                        break;
                    }
                }
            }

            stream.Position = startOffset;
            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: startOffset == 0
            );

            Queue<string> tail = new(MaxLogLines);
            var truncated = startOffset > 0;
            while (reader.ReadLine() is { } line)
            {
                if (tail.Count == MaxLogLines)
                {
                    tail.Dequeue();
                    truncated = true;
                }
                tail.Enqueue(line);
            }

            if (!truncated)
            {
                return [.. tail];
            }

            return
            [
                Logger.FormatEntry(
                    "INFO",
                    $"Showing the last {MaxLogLines} lines of today's log file."
                ),
                .. tail,
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [Logger.FormatEntry("WARN", $"Couldn't read today's log file: {ex.Message}")];
        }
    }
}
