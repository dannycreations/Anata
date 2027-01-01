using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Anata.Core;

namespace Anata.Android;

public enum AdbConnectionState
{
    Disconnected,
    Offline,
    Online,
}

internal sealed class DeviceOfflineException(string message)
    : InvalidOperationException(message) { }

internal sealed partial class AdbDevice : IDisposable
{
    private const string ScreencapLoopCommand = "while IFS= read -r _; do screencap; done";

    private const int ScreencapHeaderBytes = 16;

    private const int MaxScreencapDimension = 4096;

    private static readonly byte[] ScreencapTrigger = [10];

    private readonly string _adbPath;

    private string _serial;

    private readonly Logger? _logger;

    private readonly SemaphoreSlim _captureGate = new(1, 1);

    private readonly CancellationTokenSource _disposeCts = new();

    private readonly byte[] _screencapHeaderBuffer = new byte[ScreencapHeaderBytes];

    private byte[]? _screencapReadBuffer;

    private byte[]? _screencapRawBuffer;

    private Process? _screencapProcess;

    private Stream? _screencapStdin;

    private Stream? _screencapStdout;

    private bool? _supportsBinaryShell;

    private bool _screencapRawMode;

    private int _screencapReadPosition;

    private int _screencapReadLength;

    private bool _screencapPendingCarriageReturn;

    private int _disposed;

    private string Serial => Volatile.Read(ref _serial);

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public AdbDevice(string adbPath, string serial, Logger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);

        _adbPath = adbPath;
        _serial = serial;
        _logger = logger;
    }

    public bool UpdateSerial(string serial)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        var previous = Volatile.Read(ref _serial);
        if (string.Equals(previous, serial, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Volatile.Write(ref _serial, serial);
        _logger?.Debug($"Updated adb serial {previous} -> {serial}");
        return true;
    }

    public async Task StartServerAsync(CancellationToken cancellationToken = default)
    {
        _logger?.Debug($"Starting adb server exe='{_adbPath}'");
        var result = await RunRawAsync(["start-server"], cancellationToken, AppConstants.Timeout3Ms)
            .ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            _logger?.Warn($"adb start-server failed (exit={result.ExitCode}); continuing");
            var stderr = result.Stderr.Trim();
            if (stderr.Length > 0)
            {
                _logger?.Debug($"stderr='{stderr}'");
            }
        }
    }

    public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) =>
        ConnectAsync(AppConstants.TimeoutMs, cancellationToken);

    public async Task<bool> ConnectAsync(
        int timeoutMs,
        CancellationToken cancellationToken = default
    )
    {
        var serial = Serial;
        _logger?.Debug($"Connecting adb serial={serial}");
        var result = await RunRawAsync(["connect", serial], cancellationToken, timeoutMs)
            .ConfigureAwait(false);
        var stdout = result.Stdout.Trim();
        var stderr = result.Stderr.Trim();
        if (result.ExitCode != 0)
        {
            _logger?.Warn($"adb connect failed serial={serial} (exit={result.ExitCode})");
            var detail = stderr.Length > 0 ? stderr : stdout;
            if (detail.Length > 0)
            {
                _logger?.Debug($"output='{detail}'");
            }
            return false;
        }

        if (stdout.Length > 0)
        {
            _logger?.Debug($"adb connect response='{stdout}'");
        }

        return stdout.StartsWith("connected to", StringComparison.OrdinalIgnoreCase)
            || stdout.StartsWith("already connected to", StringComparison.OrdinalIgnoreCase);
    }

    public async Task DisconnectAsync(
        int timeoutMs = AppConstants.TimeoutMs,
        CancellationToken cancellationToken = default
    )
    {
        var serial = Serial;
        _logger?.Debug($"Disconnecting adb serial={serial}");
        var result = await RunRawAsync(["disconnect", serial], cancellationToken, timeoutMs)
            .ConfigureAwait(false);
        var stdout = result.Stdout.Trim();
        var stderr = result.Stderr.Trim();
        var detail = stdout.Length > 0 ? stdout : stderr;
        if (result.ExitCode != 0)
        {
            _logger?.Debug(
                $"adb disconnect failed serial={serial} (exit={result.ExitCode})"
                    + (detail.Length > 0 ? $" output='{detail}'" : string.Empty)
            );
            return;
        }

        if (detail.Length > 0)
        {
            _logger?.Debug($"adb disconnect response='{detail}'");
        }
    }

    public async Task<AdbConnectionState> GetConnectionStateAsync(
        int timeoutMs,
        CancellationToken cancellationToken = default
    )
    {
        var result = await RunRawAsync(DeviceArguments("get-state"), cancellationToken, timeoutMs)
            .ConfigureAwait(false);

        return ParseConnectionState(result.ExitCode, result.Stdout, result.Stderr);
    }

    public Task<bool> IsConnectedAsync(CancellationToken cancellationToken = default) =>
        IsConnectedAsync(AppConstants.TimeoutMs, cancellationToken);

    public async Task<bool> IsConnectedAsync(
        int timeoutMs,
        CancellationToken cancellationToken = default
    ) =>
        await GetConnectionStateAsync(timeoutMs, cancellationToken).ConfigureAwait(false)
        == AdbConnectionState.Online;

    public Task<string> ShellAsync(string command, CancellationToken cancellationToken = default) =>
        ShellAsync(command, AppConstants.TimeoutMs, cancellationToken);

    public async Task<string> ShellAsync(
        string command,
        int timeoutMs,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        var arguments = DeviceArguments("shell", command);
        var result = await RunRawAsync(arguments, cancellationToken, timeoutMs)
            .ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            ThrowIfOffline(arguments, result.ExitCode, result.Stderr);
            return string.Empty;
        }

        return result.Stdout.TrimEnd('\r', '\n');
    }

    public Task StopGameAsync(CancellationToken cancellationToken = default)
    {
        _logger?.Debug($"Force-stopping pkg={AppConstants.GamePackage}");
        return ShellAsync($"am force-stop {AppConstants.GamePackage}", cancellationToken);
    }

    public async Task<bool> LaunchGameAsync(CancellationToken cancellationToken = default)
    {
        // Do not pass -W: waiting for the first frame blocks past the ADB timeout during cold boot,
        // and callers already poll pidof or wait for a recognized game screen.
        var arguments = DeviceArguments(
            "shell",
            $"am start -n {AppConstants.GamePackage}/{AppConstants.GameActivity}"
        );
        var result = await RunRawAsync(arguments, cancellationToken, AppConstants.Timeout3Ms)
            .ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            ThrowIfOffline(arguments, result.ExitCode, result.Stderr);
            var detail = result.Stderr.Trim();
            if (detail.Length == 0)
            {
                detail = result.Stdout.Trim();
            }
            _logger?.Warn($"Game launch failed (exit={result.ExitCode})");
            _logger?.Debug($"pkg={AppConstants.GamePackage} output='{detail}'");
            return false;
        }

        if (HasLaunchError(result.Stdout) || HasLaunchError(result.Stderr))
        {
            _logger?.Warn("Game launch reported an error");
            var stdout = result.Stdout.Trim();
            var stderr = result.Stderr.Trim();
            _logger?.Debug(
                $"pkg={AppConstants.GamePackage}"
                    + (stdout.Length > 0 ? $" stdout='{stdout}'" : string.Empty)
                    + (stderr.Length > 0 ? $" stderr='{stderr}'" : string.Empty)
            );
            return false;
        }

        _logger?.Debug(
            $"Game launch command succeeded pkg={AppConstants.GamePackage} stdout='{result.Stdout.Trim()}'"
        );
        return true;
    }

    public Task<bool> IsGameRunningAsync(CancellationToken cancellationToken = default) =>
        IsGameRunningAsync(AppConstants.TimeoutMs, cancellationToken);

    public async Task<bool> IsGameRunningAsync(
        int timeoutMs,
        CancellationToken cancellationToken = default
    )
    {
        var output = await ShellAsync(
                $"pidof {AppConstants.GamePackage}",
                timeoutMs,
                cancellationToken
            )
            .ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(output)
            && !output.Contains("not found", StringComparison.OrdinalIgnoreCase)
            && !output.Contains("no such process", StringComparison.OrdinalIgnoreCase);
    }

    public Task<ImageFrame> CaptureAsync(CancellationToken cancellationToken = default) =>
        RunGatedAsync(
            _captureGate,
            async linkedToken =>
            {
                var recoveryTimer = Stopwatch.StartNew();
                while (true)
                {
                    var remainingMs = AppConstants.Timeout4Ms - recoveryTimer.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        throw new DeviceOfflineException(
                            $"Persistent screencap recovery timed out serial={Serial} limit={AppConstants.Timeout4Ms / 1000}s."
                        );
                    }

                    var attemptTimeoutMs = (int)Math.Min(remainingMs, AppConstants.TimeoutMs);
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(
                        linkedToken
                    );
                    timeoutCts.CancelAfter(attemptTimeoutMs);
                    try
                    {
                        return await CaptureStreamingFrameAsync(timeoutCts.Token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex)
                        when (ex
                                is IOException
                                    or InvalidDataException
                                    or OperationCanceledException
                        )
                    {
                        var wasRawMode = _screencapRawMode;
                        StopScreencapProcess();
                        linkedToken.ThrowIfCancellationRequested();

                        var timedOut = timeoutCts.IsCancellationRequested;
                        if (recoveryTimer.ElapsedMilliseconds >= AppConstants.Timeout4Ms)
                        {
                            throw new DeviceOfflineException(
                                timedOut
                                    ? $"Persistent screencap timed out serial={Serial} elapsed={recoveryTimer.Elapsed.TotalSeconds:0.0}s limit={AppConstants.Timeout4Ms / 1000}s binarySafe={wasRawMode}."
                                    : $"Persistent screencap failed serial={Serial} elapsed={recoveryTimer.Elapsed.TotalSeconds:0.0}s limit={AppConstants.Timeout4Ms / 1000}s binarySafe={wasRawMode} err='{ex.GetType().Name}: {ex.Message}'."
                            );
                        }

                        if (timedOut)
                        {
                            _logger?.Warn(
                                "Screencap stream timed out; restarting and reconnecting"
                            );
                            _logger?.Debug(
                                $"attemptLimit={attemptTimeoutMs / 1000.0:0.0}s elapsed={recoveryTimer.Elapsed.TotalSeconds:0.0}s/{AppConstants.Timeout4Ms / 1000}s binarySafe={wasRawMode} retryDelayMs={AppConstants.Delay3Ms}"
                            );
                        }
                        else
                        {
                            _logger?.Warn("Screencap stream failed; restarting and reconnecting");
                            _logger?.Debug(
                                $"elapsed={recoveryTimer.Elapsed.TotalSeconds:0.0}s/{AppConstants.Timeout4Ms / 1000}s binarySafe={wasRawMode} retryDelayMs={AppConstants.Delay3Ms} err='{ex.GetType().Name}: {ex.Message}'"
                            );
                        }
                        await Vision
                            .DelayAsync(AppConstants.Delay3Ms, linkedToken)
                            .ConfigureAwait(false);
                        var connectRemainingMs =
                            AppConstants.Timeout4Ms - recoveryTimer.ElapsedMilliseconds;
                        if (connectRemainingMs <= 0)
                        {
                            continue;
                        }

                        await ConnectAsync(
                                (int)Math.Min(connectRemainingMs, AppConstants.TimeoutMs),
                                linkedToken
                            )
                            .ConfigureAwait(false);
                    }
                }
            },
            cancellationToken
        );

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        _logger?.Debug("Resetting adb connection and persistent streams (screencap, minitouch)");
        await RunGatedAsync(
                _captureGate,
                _ =>
                {
                    StopScreencapProcess();
                    _supportsBinaryShell = null;
                    return Task.FromResult(true);
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        await RunGatedAsync(
                _tapGate,
                _ =>
                {
                    StopMinitouchProcess();
                    _minitouchBinaryReady = null;
                    return Task.FromResult(true);
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        try
        {
            await DisconnectAsync(AppConstants.TimeoutMs, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            _logger?.Debug($"adb disconnect skipped serial={Serial} err='{ex.Message}'");
        }
    }

    private async Task<T> RunGatedAsync<T>(
        SemaphoreSlim gate,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken
    )
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        using var linkedCts = LinkDisposeToken(cancellationToken);
        var linkedToken = linkedCts.Token;
        try
        {
            // Dispose() may dispose the semaphore between LinkDisposeToken and WaitAsync;
            // translate only the gate wait so unrelated errors inside action are not masked.
            try
            {
                await gate.WaitAsync(linkedToken).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(AdbDevice));
            }

            try
            {
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                return await action(linkedToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException)
            when (IsDisposed && !cancellationToken.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(AdbDevice));
        }
    }

    private CancellationTokenSource LinkDisposeToken(CancellationToken cancellationToken)
    {
        try
        {
            return CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token
            );
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(AdbDevice));
        }
    }

    private async Task<ImageFrame> CaptureStreamingFrameAsync(CancellationToken cancellationToken)
    {
        var process = await EnsureScreencapProcessAsync(cancellationToken).ConfigureAwait(false);
        using var cancelRegistration = cancellationToken.Register(
            static state => ProcessRunner.KillProcess((Process)state!),
            process
        );
        await _screencapStdin!
            .WriteAsync(ScreencapTrigger, cancellationToken)
            .ConfigureAwait(false);
        await _screencapStdin.FlushAsync(cancellationToken).ConfigureAwait(false);

        // Raw screencap frame: 16-byte little-endian header (width, height, format, colorspace),
        // followed immediately by width * height * 4 RGBA bytes.
        var header = _screencapHeaderBuffer;
        await ReadFrameBytesAsync(header, cancellationToken).ConfigureAwait(false);
        var width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
        if (
            width <= 0
            || height <= 0
            || width > MaxScreencapDimension
            || height > MaxScreencapDimension
        )
        {
            var format = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
            var colorspace = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12, 4));
            throw new InvalidDataException(
                $"Persistent screencap returned invalid dimensions {width}x{height} format={format} colorspace={colorspace} headerHex={Convert.ToHexString(header)}."
            );
        }

        // ReadFrameBytesAsync overwrites every byte or throws before returning.
        var pixels = GC.AllocateUninitializedArray<byte>(width * height * 4);
        await ReadFrameBytesAsync(pixels, cancellationToken).ConfigureAwait(false);
        return new ImageFrame(pixels, width, height);
    }

    private async Task<Process> EnsureScreencapProcessAsync(CancellationToken cancellationToken)
    {
        if (_screencapProcess is { HasExited: false } && _screencapStdout is not null)
        {
            return _screencapProcess;
        }

        StopScreencapProcess();
        var rawMode = await SupportsBinaryShellAsync(cancellationToken).ConfigureAwait(false);
        var arguments = rawMode
            ? DeviceArguments("shell", "-T", ScreencapLoopCommand)
            : DeviceArguments("shell", ScreencapLoopCommand);

        if (!TryStartPersistentProcess(arguments, out var process))
        {
            throw new InvalidOperationException(
                $"Failed to start adb executable '{_adbPath}' for persistent screencap serial={Serial} args='{string.Join(' ', arguments)}'."
            );
        }

        if (!rawMode)
        {
            _screencapReadBuffer ??= new byte[81920];
            _screencapRawBuffer ??= new byte[81920];
        }

        _screencapRawMode = rawMode;
        _screencapProcess = process;
        _screencapStdin = process.StandardInput.BaseStream;
        _screencapStdout = process.StandardOutput.BaseStream;
        _logger?.Debug(
            $"Started persistent screencap pid={process.Id} binarySafe={rawMode} args='{string.Join(' ', arguments)}'"
        );
        return process;
    }

    private async Task<bool> SupportsBinaryShellAsync(CancellationToken cancellationToken)
    {
        if (_supportsBinaryShell is { } cached)
        {
            return cached;
        }

        var result = await RunRawAsync(
                DeviceArguments("shell", "-T", "printf 'a\\nb'"),
                cancellationToken
            )
            .ConfigureAwait(false);
        // Do not cache transient command failures (e.g. device offline during restart).
        if (result.ExitCode != 0)
        {
            _logger?.Warn("Binary-safe shell probe failed; using CRLF decoding temporarily");
            _logger?.Debug($"exit={result.ExitCode} stderr='{result.Stderr.Trim()}'");
            return false;
        }

        var supported = result.Stdout == "a\nb";
        _supportsBinaryShell = supported;
        _logger?.Debug(
            $"Binary-safe shell probe complete binarySafe={supported} stdoutLen={result.Stdout.Length} hasCrLf={result.Stdout.Contains("\r\n", StringComparison.Ordinal)}"
        );
        return supported;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _disposeCts.Cancel();
        var captureDrained = false;
        try
        {
            captureDrained = StopAfterDrain(_captureGate, "captureGate", StopScreencapProcess);
        }
        finally
        {
            if (captureDrained)
            {
                _captureGate.Dispose();
            }
        }

        var tapDrained = false;
        try
        {
            tapDrained = StopAfterDrain(_tapGate, "tapGate", StopMinitouchProcess);
        }
        finally
        {
            if (tapDrained)
            {
                _tapGate.Dispose();
            }

            if (captureDrained && tapDrained)
            {
                _disposeCts.Dispose();
            }
        }
    }

    private bool StopAfterDrain(SemaphoreSlim gate, string gateName, Action stop)
    {
        if (!gate.Wait(AppConstants.TimeoutMs))
        {
            _logger?.Warn($"Timed out waiting for {gateName} during AdbDevice.Dispose()");
            return false;
        }

        stop();
        return true;
    }

    private bool TryStartPersistentProcess(
        string[] arguments,
        [NotNullWhen(true)] out Process? process
    )
    {
        if (!ProcessRunner.TryStartPersistent(_adbPath, arguments, out process))
        {
            return false;
        }

        DrainStream(process.StandardError.BaseStream);
        return true;
    }

    private static void DrainStream(Stream stream) =>
        stream
            .CopyToAsync(Stream.Null, CancellationToken.None)
            .ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default
            );

    private static void StopProcess(ref Process? field)
    {
        var process = field;
        if (process is null)
        {
            return;
        }

        field = null;
        ProcessRunner.KillProcess(process);
        process.Dispose();
    }

    private void StopScreencapProcess()
    {
        _screencapRawMode = false;
        _screencapReadPosition = 0;
        _screencapReadLength = 0;
        _screencapPendingCarriageReturn = false;
        _screencapReadBuffer = null;
        _screencapRawBuffer = null;
        _screencapStdin = null;
        _screencapStdout = null;
        StopProcess(ref _screencapProcess);
    }

    private ValueTask ReadFrameBytesAsync(
        Memory<byte> destination,
        CancellationToken cancellationToken
    )
    {
        if (_screencapRawMode)
        {
            return _screencapStdout!.ReadExactlyAsync(destination, cancellationToken);
        }

        var available = _screencapReadLength - _screencapReadPosition;
        if (available >= destination.Length)
        {
            _screencapReadBuffer
                .AsSpan(_screencapReadPosition, destination.Length)
                .CopyTo(destination.Span);
            _screencapReadPosition += destination.Length;
            return ValueTask.CompletedTask;
        }

        return new ValueTask(ReadScreencapExactlyAsync(destination, cancellationToken));
    }

    private async Task ReadScreencapExactlyAsync(
        Memory<byte> destination,
        CancellationToken cancellationToken
    )
    {
        var readBuffer = _screencapReadBuffer!;
        var written = 0;
        while (written < destination.Length)
        {
            if (_screencapReadPosition >= _screencapReadLength)
            {
                await FillScreencapBufferAsync(cancellationToken).ConfigureAwait(false);
            }
            var available = _screencapReadLength - _screencapReadPosition;
            var count = Math.Min(available, destination.Length - written);
            readBuffer.AsSpan(_screencapReadPosition, count).CopyTo(destination.Span[written..]);
            _screencapReadPosition += count;
            written += count;
        }
    }

    private async Task FillScreencapBufferAsync(CancellationToken cancellationToken)
    {
        // Fallback for devices without binary-clean `adb shell -T`:
        // PTY translates LF to CRLF, so decode CRLF back to LF.
        var readBuffer = _screencapReadBuffer!;
        var rawBuffer = _screencapRawBuffer!;
        while (true)
        {
            // Read one byte short: a carried-over CR can emit one extra decoded byte.
            var rawRead = await _screencapStdout!
                .ReadAsync(rawBuffer.AsMemory(0, readBuffer.Length - 1), cancellationToken)
                .ConfigureAwait(false);
            if (rawRead == 0)
            {
                throw new EndOfStreamException("Persistent screencap stream ended.");
            }

            var decoded = 0;
            var offset = 0;
            if (_screencapPendingCarriageReturn)
            {
                _screencapPendingCarriageReturn = false;
                if (rawBuffer[0] == (byte)'\n')
                {
                    readBuffer[decoded++] = (byte)'\n';
                    offset = 1;
                }
                else
                {
                    readBuffer[decoded++] = (byte)'\r';
                }
            }

            while (offset < rawRead)
            {
                var remaining = rawBuffer.AsSpan(offset, rawRead - offset);
                var crIndex = remaining.IndexOf((byte)'\r');
                if (crIndex < 0)
                {
                    remaining.CopyTo(readBuffer.AsSpan(decoded));
                    decoded += remaining.Length;
                    break;
                }

                if (crIndex > 0)
                {
                    remaining[..crIndex].CopyTo(readBuffer.AsSpan(decoded));
                    decoded += crIndex;
                }

                offset += crIndex + 1;
                if (offset < rawRead)
                {
                    if (rawBuffer[offset] == (byte)'\n')
                    {
                        readBuffer[decoded++] = (byte)'\n';
                        offset++;
                    }
                    else
                    {
                        readBuffer[decoded++] = (byte)'\r';
                    }
                }
                else
                {
                    _screencapPendingCarriageReturn = true;
                }
            }

            if (decoded > 0)
            {
                _screencapReadPosition = 0;
                _screencapReadLength = decoded;
                return;
            }
        }
    }

    private string[] DeviceArguments(params string[] command) => ["-s", Serial, .. command];

    private static bool HasLaunchError(string output) =>
        output.Contains("Error:", StringComparison.OrdinalIgnoreCase)
        && output.Contains(AppConstants.GamePackage, StringComparison.OrdinalIgnoreCase);

    internal static AdbConnectionState ParseConnectionState(
        int exitCode,
        string stdout,
        string stderr
    )
    {
        var trimmedStdout = stdout.Trim();
        if (exitCode == 0 && trimmedStdout.Equals("device", StringComparison.OrdinalIgnoreCase))
        {
            return AdbConnectionState.Online;
        }

        if (
            trimmedStdout.Equals("offline", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("offline", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("still connecting", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("still authorizing", StringComparison.OrdinalIgnoreCase)
        )
        {
            return AdbConnectionState.Offline;
        }

        return AdbConnectionState.Disconnected;
    }

    internal static bool IsOfflineError(string error, string serial) =>
        error.Contains("device offline", StringComparison.OrdinalIgnoreCase)
        || error.Contains($"device '{serial}' not found", StringComparison.OrdinalIgnoreCase)
        || error.Contains("device not found", StringComparison.OrdinalIgnoreCase)
        || error.Contains("no devices/emulators found", StringComparison.OrdinalIgnoreCase)
        || error.Contains("no emulators found", StringComparison.OrdinalIgnoreCase)
        || error.Contains("no devices found", StringComparison.OrdinalIgnoreCase)
        || error.Contains("error: closed", StringComparison.OrdinalIgnoreCase);

    private void ThrowIfOffline(string[] arguments, int exitCode, string stderr)
    {
        var error = stderr.Trim();
        if (IsOfflineError(error, Serial))
        {
            throw new DeviceOfflineException(FormatCommandFailure(arguments, exitCode, error));
        }
    }

    private string FormatCommandFailure(string[] arguments, int exitCode, string error) =>
        $"adb command '{string.Join(' ', arguments)}' serial={Serial} failed exit={exitCode}. stderr='{error}'";

    private async Task RunAsync(string[] arguments, CancellationToken cancellationToken)
    {
        var result = await RunRawAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            ThrowIfOffline(arguments, result.ExitCode, result.Stderr);
            throw new InvalidOperationException(
                FormatCommandFailure(arguments, result.ExitCode, result.Stderr.Trim())
            );
        }
    }

    private async Task<(string Stdout, string Stderr, int ExitCode)> RunRawAsync(
        string[] arguments,
        CancellationToken cancellationToken,
        int timeoutMs = AppConstants.TimeoutMs
    )
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            return await ProcessRunner
                .RunCaptureAsync(_adbPath, arguments, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DeviceOfflineException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"adb command '{string.Join(' ', arguments)}' timed out after {timeoutMs / 1000.0:0.###}s serial={Serial}."
                )
            );
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            throw new InvalidOperationException(
                $"Failed to run adb executable '{_adbPath}' serial={Serial} args='{string.Join(' ', arguments)}'.",
                ex
            );
        }
    }
}
