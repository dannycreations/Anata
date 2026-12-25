using System.Globalization;
using System.Text;

namespace Anata.Core;

internal sealed class Logger(
    string? logDirectory = null,
    int retentionDays = 0,
    int maxSizeMb = 0,
    Action<string>? lineSink = null
) : IDisposable
{
    private const string TimestampFormat = "HH:mm:ss.fff";
    private const long BytesPerMegabyte = 1024 * 1024;
    private const long FileRetryIntervalMs = 30_000;
    private const string DebugLevel = "DEBUG";
    private const string InfoLevel = "INFO";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false
    );
    private static readonly Lock SharedFileGate = new();

    private readonly Lock _writeGate = new();
    private readonly string? _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
        ? null
        : Path.GetFullPath(logDirectory);
    private readonly int _retentionDays = retentionDays;
    private readonly int _maxSizeMb = maxSizeMb;
    private readonly Action<string>? _lineSink = lineSink;
    private StreamWriter? _file;
    private DateOnly _fileDate;
    private DateOnly _lastCleanupDate;
    private long _retryOpenAtTick;
    private bool _reportedFileError;
    private volatile bool _disposed;

    public static string FormatEntry(string level, string message, DateTime? timestamp = null)
    {
        var timeText = (timestamp ?? DateTime.Now).ToString(
            TimestampFormat,
            CultureInfo.InvariantCulture
        );
        return $"{timeText} {level, -5} {message}";
    }

    public void Debug(string message) => Write(message, DebugLevel, exception: null);

    public void Info(string message) => Write(message, InfoLevel, exception: null);

    public void Warn(string message) => Write(message, "WARN", exception: null);

    public void Error(string message, Exception? exception = null) =>
        Write(message, "ERROR", exception);

    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisposeFileQuietly();
        }
    }

    private void Write(string message, string level, Exception? exception)
    {
        if (_disposed || (level == DebugLevel && _logDirectory is null && _lineSink is null))
        {
            return;
        }

        var now = DateTime.Now;
        var entry = FormatEntry(level, message, now);
        if (exception is not null)
        {
            entry += $"{Environment.NewLine}{exception}";
        }

        var writeError = _logDirectory is null
            ? null
            : WriteToFile(_logDirectory, entry, DateOnly.FromDateTime(now));
        if (writeError is not null)
        {
            if (_lineSink is not null)
            {
                _lineSink(FormatEntry("WARN", writeError, now));
            }
            else
            {
                Console.Error.WriteLine(writeError);
            }
        }

        if (_lineSink is not null)
        {
            _lineSink(entry);
            return;
        }

        if (level == DebugLevel)
        {
            return;
        }

        var timestamp = entry.AsSpan(0, TimestampFormat.Length);
        var consoleEntry =
            level == InfoLevel ? $"{timestamp} {message}" : $"{timestamp} {level} {message}";
        if (exception is not null)
        {
            consoleEntry += $": {exception.Message}";
        }

        Console.Out.WriteLine(consoleEntry);
    }

    internal static string FileNameFor(DateOnly date) =>
        date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log";

    private string? WriteToFile(string logDirectory, string entry, DateOnly today)
    {
        string? writeError = null;
        lock (_writeGate)
        {
            if (_disposed)
            {
                return null;
            }

            var rollingOver = today != _fileDate;
            if (rollingOver || (_file is null && Environment.TickCount64 >= _retryOpenAtTick))
            {
                DisposeFileQuietly();
                if (rollingOver)
                {
                    _reportedFileError = false;
                    _retryOpenAtTick = 0;
                    _fileDate = today;
                }

                var todayPath = Path.Combine(logDirectory, FileNameFor(today));
                if (TryOpen(todayPath, out var openError) is { } opened)
                {
                    _file = opened;
                    _reportedFileError = false;
                    _retryOpenAtTick = 0;
                }
                else
                {
                    _retryOpenAtTick = Environment.TickCount64 + FileRetryIntervalMs;
                    if (openError is not null && !_reportedFileError)
                    {
                        _reportedFileError = true;
                        writeError = openError;
                    }
                }

                if (today > _lastCleanupDate)
                {
                    _lastCleanupDate = today;
                    DeleteExpiredLogs(logDirectory, today, todayPath);
                }
            }

            if (_file is null)
            {
                return writeError;
            }

            try
            {
                lock (SharedFileGate)
                {
                    _file.WriteLine(entry);
                }
                return null;
            }
            catch (IOException ex)
            {
                DisposeFileQuietly();
                _retryOpenAtTick = Environment.TickCount64 + FileRetryIntervalMs;
                if (!_reportedFileError)
                {
                    _reportedFileError = true;
                    return $"Couldn't write to log file '{FileNameFor(today)}': {ex.Message}";
                }

                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }
    }

    private void DisposeFileQuietly()
    {
        var file = _file;
        _file = null;
        if (file is null)
        {
            return;
        }

        try
        {
            file.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    private void DeleteExpiredLogs(string logDirectory, DateOnly today, string todayPath)
    {
        if (_retentionDays <= 0 && _maxSizeMb <= 0)
        {
            return;
        }

        var oldest =
            _retentionDays > 0 && _retentionDays < today.DayNumber
                ? today.ToDateTime(TimeOnly.MinValue).AddDays(-_retentionDays)
                : DateTime.MinValue;
        foreach (var path in ExistingLogFiles(logDirectory))
        {
            if (string.Equals(path, todayPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            TryDeleteExpired(path, oldest);
        }
    }

    private static string[] ExistingLogFiles(string logDirectory)
    {
        try
        {
            return Directory.GetFiles(logDirectory, "*.log", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void TryDeleteExpired(string path, DateTime oldest)
    {
        try
        {
            var file = new FileInfo(path);
            var tooOld = _retentionDays > 0 && file.LastWriteTime < oldest;
            var tooBig = _maxSizeMb > 0 && file.Length > _maxSizeMb * BytesPerMegabyte;
            if (tooOld || tooBig)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or FileNotFoundException) { }
    }

    private static StreamWriter? TryOpen(string logFilePath, out string? error)
    {
        FileStream? stream = null;
        try
        {
            var directory = Path.GetDirectoryName(logFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            stream = new FileStream(
                logFilePath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite
            );
            error = null;
            return new StreamWriter(stream, Utf8NoBom) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stream?.Dispose();
            error = $"Couldn't open log file '{Path.GetFileName(logFilePath)}': {ex.Message}";
            return null;
        }
    }
}
