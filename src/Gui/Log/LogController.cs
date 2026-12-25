using System.Text;
using Anata.Config;
using Anata.Core;
using Anata.Gui.Profile;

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

    public static bool Matches(LogLevelFilter filter, string? entryLevel) =>
        filter == LogLevelFilter.All
        || string.Equals(entryLevel, LevelName(filter), StringComparison.Ordinal);

    private static string LevelName(LogLevelFilter filter) =>
        filter switch
        {
            LogLevelFilter.Debug => "DEBUG",
            LogLevelFilter.Info => "INFO",
            LogLevelFilter.Warn => "WARN",
            LogLevelFilter.Error => "ERROR",
            _ => string.Empty,
        };
}

internal static class LogEntryParser
{
    public static bool TryGetLevel(string? line, out string level)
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
            level = string.Empty;
            return false;
        }

        var end = 13;
        while (end < line.Length && line[end] is not (' ' or '\r' or '\n'))
        {
            end++;
        }

        switch (line.AsSpan(13, end - 13))
        {
            case "DEBUG":
                level = "DEBUG";
                return true;
            case "INFO":
                level = "INFO";
                return true;
            case "WARN":
                level = "WARN";
                return true;
            case "ERROR":
                level = "ERROR";
                return true;
            default:
                level = string.Empty;
                return false;
        }
    }
}

internal sealed class LogController
{
    private const int MaxLogLines = 500;
    private const int MaxEntries = 2000;

    private sealed class LogEntry(string? level, string text)
    {
        public string? Level { get; } = level;
        public string Text { get; set; } = text;
    }

    private readonly Lock _gate = new();
    private readonly Queue<LogEntry> _entries = [];
    private readonly Func<string?> _getSelectedProfile;
    private readonly Action<string> _appendLine;
    private readonly Action<IReadOnlyList<string>> _setLines;
    private readonly Action _clearView;

    private LogEntry? _lastEntry;
    private LogLevelFilter _level = LogLevelFilter.All;
    private ProfileSession? _currentSession;

    public LogController(
        Func<string?> getSelectedProfile,
        Action<string> appendLine,
        Action<IReadOnlyList<string>> setLines,
        Action clearView
    )
    {
        _getSelectedProfile = getSelectedProfile;
        _appendLine = appendLine;
        _setLines = setLines;
        _clearView = clearView;
    }

    public void ShowFor(ProfileSession? session)
    {
        DetachCurrent();
        if (session is null)
        {
            lock (_gate)
            {
                _entries.Clear();
                _lastEntry = null;
            }

            _setLines([]);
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

    public void AppendLine(string line)
    {
        bool shouldAppend;
        lock (_gate)
        {
            shouldAppend = AddEntryLocked(line);
        }

        if (shouldAppend)
        {
            _appendLine(line);
        }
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
            AppendLine(Logger.FormatEntry("WARN", warning));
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

    public void Detach() => DetachCurrent();

    private bool AddEntryLocked(string line)
    {
        if (LogEntryParser.TryGetLevel(line, out var level))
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

    private void DetachCurrent()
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
    }

    private void OnSessionLine(ProfileSession session, string line)
    {
        bool shouldAppend;
        lock (_gate)
        {
            if (!ReferenceEquals(_currentSession, session))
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

        session.ClearLines();
        _clearView();
    }

    private static IReadOnlyList<string> ReadTodaysLogTail(string profileDirectory)
    {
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
            using var reader = new StreamReader(stream, Encoding.UTF8);

            Queue<string> tail = new(MaxLogLines);
            var truncated = false;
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
