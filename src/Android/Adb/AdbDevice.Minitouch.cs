using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Anata.Core;

namespace Anata.Android;

internal sealed partial class AdbDevice
{
    private const string MinitouchTempRemotePath = "/sdcard/minitouch";

    private const int MinitouchPressure = 50;

    private const int MinitouchNormalizedMax = 32767;

    private const int FallbackSwipeDurationMs = 350;

    private const int MinitouchStartupDelayMs = 100;

    private const int DragMoveStepPixels = 10;

    private const int DragMoveWaitMs = 5;

    private const int DragStartWaitMs = 100;

    private const int DragEndWaitMs = 90;

    private static readonly TimeSpan MinitouchWriteTimeout = TimeSpan.FromSeconds(15);

    private static readonly string LocalMinitouchBinaryPath = Vision.ResolveAssetFile(
        Path.Combine(AndroidConstants.MinitouchAssetsDirectory, "minitouch")
    );

    private readonly SemaphoreSlim _tapGate = new(1, 1);

    private Process? _minitouchProcess;

    private Stream? _minitouchStdin;

    private int _minitouchWidth = AndroidConstants.ScreenWidth;

    private int _minitouchHeight = AndroidConstants.ScreenHeight;

    private bool? _minitouchBinaryReady;

    private volatile bool _warnedMissingMinitouch;

    private volatile bool _warnedMinitouchFallback;

    public Task<bool> EnsureMinitouchBinaryAsync(CancellationToken cancellationToken = default) =>
        RunGatedAsync(
            _tapGate,
            async linkedToken =>
            {
                if (_minitouchBinaryReady == true)
                {
                    return true;
                }

                try
                {
                    return await EnsureMinitouchBinaryCoreAsync(linkedToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                    when (ex
                            is not DeviceOfflineException
                                and (
                                    IOException
                                    or InvalidOperationException
                                    or System.ComponentModel.Win32Exception
                                )
                    )
                {
                    _minitouchBinaryReady = false;
                    _warnedMinitouchFallback = true;
                    _logger?.Warn(
                        $"Failed to prepare minitouch binary serial={_serial} remote='{AndroidConstants.MinitouchRemotePath}' err='{ex.GetType().Name}: {ex.Message}'; disabling minitouch and falling back to 'adb shell input'"
                    );
                    return false;
                }
            },
            cancellationToken
        );

    public async Task TapAsync(
        int x,
        int y,
        int delayMilliseconds = 0,
        CancellationToken cancellationToken = default
    )
    {
        var written = await WriteMinitouchCommandsAsync(
                (width, height) => TapCommands(x, y, width, height),
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!written)
        {
            WarnInputFallbackOnce();
            await RunAsync(
                    DeviceArguments(
                        "shell",
                        "input",
                        "tap",
                        x.ToString(CultureInfo.InvariantCulture),
                        y.ToString(CultureInfo.InvariantCulture)
                    ),
                    throwOnNonZeroExit: true,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        await Vision.DelayAsync(delayMilliseconds, cancellationToken).ConfigureAwait(false);
    }

    public async Task DragAsync(
        int x1,
        int y1,
        int x2,
        int y2,
        CancellationToken cancellationToken = default
    )
    {
        var written = await WriteMinitouchCommandsAsync(
                (width, height) => DragCommands(x1, y1, x2, y2, width, height),
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!written)
        {
            WarnInputFallbackOnce();
            await RunAsync(
                    DeviceArguments(
                        "shell",
                        "input",
                        "swipe",
                        x1.ToString(CultureInfo.InvariantCulture),
                        y1.ToString(CultureInfo.InvariantCulture),
                        x2.ToString(CultureInfo.InvariantCulture),
                        y2.ToString(CultureInfo.InvariantCulture),
                        FallbackSwipeDurationMs.ToString(CultureInfo.InvariantCulture)
                    ),
                    throwOnNonZeroExit: true,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    public Task<bool> TryRunMinitouchScriptAsync(
        string scriptContent,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptContent);
        return WriteMinitouchCommandsAsync((_, _) => scriptContent, cancellationToken);
    }

    private void WarnInputFallbackOnce()
    {
        if (!_warnedMinitouchFallback)
        {
            _warnedMinitouchFallback = true;
            _logger?.Warn(
                $"Input fallback active serial={_serial}; minitouch unavailable, using 'adb shell input'"
            );
        }
    }

    private Task<bool> WriteMinitouchCommandsAsync(
        Func<int, int, string> buildCommands,
        CancellationToken cancellationToken
    ) =>
        RunGatedAsync(
            _tapGate,
            async linkedToken =>
            {
                if (!await EnsureMinitouchAsync(linkedToken).ConfigureAwait(false))
                {
                    return false;
                }

                var process = _minitouchProcess!;
                var commands = buildCommands(_minitouchWidth, _minitouchHeight);
                var maxByteCount = Encoding.ASCII.GetMaxByteCount(commands.Length);
                var buffer = ArrayPool<byte>.Shared.Rent(maxByteCount);
                var byteCount = 0;
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(linkedToken);
                timeoutCts.CancelAfter(MinitouchWriteTimeout);
                try
                {
                    // Dispose the cancellation callback before any catch block disposes the process.
                    using var cancelRegistration = timeoutCts.Token.Register(
                        static state => ProcessRunner.KillProcess((Process)state!),
                        process
                    );
                    byteCount = Encoding.ASCII.GetBytes(commands, buffer);
                    await _minitouchStdin!
                        .WriteAsync(buffer.AsMemory(0, byteCount), timeoutCts.Token)
                        .ConfigureAwait(false);
                    await _minitouchStdin.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (_warnedMinitouchFallback)
                    {
                        _warnedMinitouchFallback = false;
                        _logger?.Debug($"Minitouch input recovered serial={_serial}");
                    }
                    return true;
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    StopMinitouchProcess();
                    linkedToken.ThrowIfCancellationRequested();

                    _warnedMinitouchFallback = true;
                    _logger?.Warn(
                        timeoutCts.IsCancellationRequested
                            ? $"Minitouch write timed out serial={_serial} timeout={MinitouchWriteTimeout.TotalSeconds:0}s bytes={byteCount}; killing minitouch and falling back to 'adb shell input'"
                            : $"Minitouch pipe broke serial={_serial} bytes={byteCount} err='{ex.GetType().Name}: {ex.Message}'; killing minitouch and falling back to 'adb shell input'"
                    );
                    return false;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            },
            cancellationToken
        );

    private async Task<bool> EnsureMinitouchAsync(CancellationToken cancellationToken)
    {
        if (_minitouchProcess is { HasExited: false } && _minitouchStdin is not null)
        {
            return true;
        }

        StopMinitouchProcess();
        if (_minitouchBinaryReady == false)
        {
            return false;
        }

        try
        {
            var sizeOutput = await ShellAsync("wm size", cancellationToken).ConfigureAwait(false);
            if (TryParseWmSize(sizeOutput, out var width, out var height))
            {
                _minitouchWidth = width;
                _minitouchHeight = height;
                _logger?.Debug(
                    $"Minitouch coordinate size serial={_serial} size={width}x{height} raw='{sizeOutput.Trim()}'"
                );
            }
            else
            {
                _logger?.Warn(
                    $"Unparseable 'wm size' output serial={_serial} raw='{sizeOutput.Trim()}'; keeping {_minitouchWidth}x{_minitouchHeight}"
                );
            }

            if (
                !TryStartPersistentProcess(
                    DeviceArguments("shell", AndroidConstants.MinitouchRemotePath + " -i"),
                    out var process
                )
            )
            {
                _warnedMinitouchFallback = true;
                _logger?.Warn(
                    $"Failed to launch minitouch serial={_serial} cmd='{AndroidConstants.MinitouchRemotePath} -i' adb='{_adbPath}'; falling back to 'adb shell input'"
                );
                return false;
            }

            DrainStream(process.StandardOutput.BaseStream);
            _minitouchProcess = process;
            _minitouchStdin = process.StandardInput.BaseStream;

            await Task.Delay(MinitouchStartupDelayMs, cancellationToken).ConfigureAwait(false);
            if (process.HasExited)
            {
                _warnedMinitouchFallback = true;
                _minitouchBinaryReady = false;
                _logger?.Warn(
                    $"Minitouch exited immediately serial={_serial} exit={process.ExitCode} path='{AndroidConstants.MinitouchRemotePath}' after={MinitouchStartupDelayMs}ms; disabling minitouch and falling back to 'adb shell input'"
                );
                StopMinitouchProcess();
                return false;
            }

            _logger?.Debug(
                $"Started persistent minitouch serial={_serial} pid={process.Id} size={_minitouchWidth}x{_minitouchHeight}"
            );
            return true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or DeviceOfflineException)
        {
            StopMinitouchProcess();
            throw;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or InvalidOperationException
                        or System.ComponentModel.Win32Exception
            )
        {
            _warnedMinitouchFallback = true;
            _logger?.Warn(
                $"Minitouch initialization failed serial={_serial} err='{ex.GetType().Name}: {ex.Message}'; falling back to 'adb shell input'"
            );
            StopMinitouchProcess();
            return false;
        }
    }

    private async Task<bool> EnsureMinitouchBinaryCoreAsync(CancellationToken cancellationToken)
    {
        var existsOutput = await ShellAsync(
                $"test -f {AndroidConstants.MinitouchRemotePath} "
                    + $"&& test -s {AndroidConstants.MinitouchRemotePath} "
                    + $"&& (test -x {AndroidConstants.MinitouchRemotePath} || chmod 755 {AndroidConstants.MinitouchRemotePath}) "
                    + "&& echo 1",
                cancellationToken
            )
            .ConfigureAwait(false);
        if (existsOutput.Trim().Equals("1", StringComparison.Ordinal))
        {
            _minitouchBinaryReady = true;
            _logger?.Debug(
                $"Minitouch binary present serial={_serial} remote='{AndroidConstants.MinitouchRemotePath}'; skipping push"
            );
            return true;
        }

        if (!File.Exists(LocalMinitouchBinaryPath))
        {
            _minitouchBinaryReady = false;
            if (!_warnedMissingMinitouch)
            {
                _warnedMissingMinitouch = true;
                _warnedMinitouchFallback = true;
                _logger?.Warn(
                    $"Local minitouch binary missing path='{LocalMinitouchBinaryPath}' serial={_serial}; disabling minitouch and using 'adb shell input'"
                );
            }
            return false;
        }

        _logger?.Debug(
            $"Pushing minitouch binary serial={_serial} local='{LocalMinitouchBinaryPath}' temp='{MinitouchTempRemotePath}' dest='{AndroidConstants.MinitouchRemotePath}'"
        );
        await RunAsync(
                DeviceArguments("push", LocalMinitouchBinaryPath, MinitouchTempRemotePath),
                throwOnNonZeroExit: true,
                cancellationToken
            )
            .ConfigureAwait(false);
        await RunAsync(
                DeviceArguments(
                    "shell",
                    $"(cp {MinitouchTempRemotePath} {AndroidConstants.MinitouchRemotePath} 2>/dev/null "
                        + $"|| test -x {AndroidConstants.MinitouchRemotePath}) "
                        + $"&& chmod 755 {AndroidConstants.MinitouchRemotePath}"
                ),
                throwOnNonZeroExit: true,
                cancellationToken
            )
            .ConfigureAwait(false);
        _minitouchBinaryReady = true;
        _logger?.Debug(
            $"Installed minitouch binary serial={_serial} dest='{AndroidConstants.MinitouchRemotePath}'"
        );
        return true;
    }

    private void StopMinitouchProcess()
    {
        _minitouchStdin = null;
        StopProcess(ref _minitouchProcess);
    }

    private static string TapCommands(int x, int y, int width, int height) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"d 0 {ToNormalized(x, width)} {ToNormalized(y, height)} {MinitouchPressure}\nc\nu 0\nc\n"
        );

    private static string DragCommands(int x1, int y1, int x2, int y2, int width, int height)
    {
        var distance = Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1));
        var steps = Math.Max(1, distance / DragMoveStepPixels);
        var commands = new StringBuilder(96 + steps * 36);
        commands.Append(
            CultureInfo.InvariantCulture,
            $"d 0 {ToNormalized(x1, width)} {ToNormalized(y1, height)} {MinitouchPressure}\nc\nw {DragStartWaitMs}\n"
        );
        for (var step = 1; step <= steps; step++)
        {
            var x = x1 + (x2 - x1) * step / steps;
            var y = y1 + (y2 - y1) * step / steps;
            commands.Append(
                CultureInfo.InvariantCulture,
                $"m 0 {ToNormalized(x, width)} {ToNormalized(y, height)} {MinitouchPressure}\nc\nw {DragMoveWaitMs}\n"
            );
        }

        commands.Append(CultureInfo.InvariantCulture, $"u 0\nc\nw {DragEndWaitMs}\n");
        return commands.ToString();
    }

    private static int ToNormalized(int value, int deviceDimension) =>
        Math.Clamp(
            (int)Math.Round(value * (double)MinitouchNormalizedMax / Math.Max(1, deviceDimension)),
            0,
            MinitouchNormalizedMax
        );

    private static bool TryParseWmSize(string output, out int width, out int height)
    {
        width = 0;
        height = 0;
        const string OverridePrefix = "Override size:";
        const string PhysicalPrefix = "Physical size:";
        var start = output.IndexOf(OverridePrefix, StringComparison.OrdinalIgnoreCase);
        var prefixLength = OverridePrefix.Length;
        if (start < 0)
        {
            start = output.IndexOf(PhysicalPrefix, StringComparison.OrdinalIgnoreCase);
            prefixLength = PhysicalPrefix.Length;
        }
        if (start < 0)
        {
            return false;
        }

        var tail = output.AsSpan(start + prefixLength);
        var lineEnd = tail.IndexOfAny('\r', '\n');
        if (lineEnd >= 0)
        {
            tail = tail[..lineEnd];
        }
        tail = tail.Trim();
        var xIndex = tail.IndexOf('x');
        return xIndex > 0
            && int.TryParse(
                tail[..xIndex].Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out width
            )
            && int.TryParse(
                tail[(xIndex + 1)..].Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out height
            )
            && width > 0
            && height > 0;
    }
}
