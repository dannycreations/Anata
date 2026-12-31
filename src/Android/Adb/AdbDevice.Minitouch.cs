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

    private const int DragStartWaitMs = 100;
    private const int DragStepWaitMs = 5;
    private const int DragEndWaitMs = 100;

    private readonly SemaphoreSlim _tapGate = new(1, 1);

    private Process? _minitouchProcess;

    private Stream? _minitouchStdin;

    private int _minitouchWidth = AppConstants.ScreenWidth;
    private int _minitouchHeight = AppConstants.ScreenHeight;

    private bool? _minitouchBinaryReady;

    private bool _warnedMissingMinitouch;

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
                        "Failed to prepare minitouch binary; disabling and falling back to 'adb shell input'"
                    );
                    _logger?.Debug(
                        $"remote='{AppConstants.MinitouchRemotePath}' err='{ex.GetType().Name}: {ex.Message}'"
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
            var durationMs =
                DragStartWaitMs + DragStepCount(x1, y1, x2, y2) * DragStepWaitMs + DragEndWaitMs;
            await RunAsync(
                    DeviceArguments(
                        "shell",
                        "input",
                        "swipe",
                        x1.ToString(CultureInfo.InvariantCulture),
                        y1.ToString(CultureInfo.InvariantCulture),
                        x2.ToString(CultureInfo.InvariantCulture),
                        y2.ToString(CultureInfo.InvariantCulture),
                        durationMs.ToString(CultureInfo.InvariantCulture)
                    ),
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
            _logger?.Warn("Minitouch unavailable; falling back to 'adb shell input'");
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
                timeoutCts.CancelAfter(AppConstants.TimeoutMs);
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
                        _logger?.Debug(
                            $"Minitouch input recovered size={_minitouchWidth}x{_minitouchHeight}"
                        );
                    }
                    return true;
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    StopMinitouchProcess();
                    linkedToken.ThrowIfCancellationRequested();

                    _warnedMinitouchFallback = true;
                    if (timeoutCts.IsCancellationRequested)
                    {
                        _logger?.Warn(
                            "Minitouch write timed out; falling back to 'adb shell input'"
                        );
                        _logger?.Debug(
                            $"timeout={AppConstants.TimeoutMs / 1000}s bytes={byteCount}"
                        );
                    }
                    else
                    {
                        _logger?.Warn("Minitouch pipe broke; falling back to 'adb shell input'");
                        _logger?.Debug(
                            $"bytes={byteCount} err='{ex.GetType().Name}: {ex.Message}'"
                        );
                    }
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
                    $"Minitouch display size={width}x{height} raw='{sizeOutput.Trim()}'"
                );
            }
            else
            {
                _logger?.Warn(
                    $"Could not parse 'wm size'; keeping {_minitouchWidth}x{_minitouchHeight}"
                );
                _logger?.Debug($"raw='{sizeOutput.Trim()}'");
            }

            if (
                !TryStartPersistentProcess(
                    DeviceArguments("shell", AppConstants.MinitouchRemotePath + " -i"),
                    out var process
                )
            )
            {
                _minitouchBinaryReady = false;
                _warnedMinitouchFallback = true;
                _logger?.Warn(
                    "Failed to launch minitouch; disabling and falling back to 'adb shell input'"
                );
                _logger?.Debug($"cmd='{AppConstants.MinitouchRemotePath} -i' adb='{_adbPath}'");
                return false;
            }

            DrainStream(process.StandardOutput.BaseStream);
            _minitouchProcess = process;
            _minitouchStdin = process.StandardInput.BaseStream;

            await Task.Delay(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);
            if (process.HasExited)
            {
                _warnedMinitouchFallback = true;
                _minitouchBinaryReady = false;
                _logger?.Warn(
                    "Minitouch exited immediately; disabling and falling back to 'adb shell input'"
                );
                _logger?.Debug(
                    $"exit={process.ExitCode} path='{AppConstants.MinitouchRemotePath}' afterMs={AppConstants.DelayMs}"
                );
                StopMinitouchProcess();
                return false;
            }

            _logger?.Debug(
                $"Started persistent minitouch pid={process.Id} size={_minitouchWidth}x{_minitouchHeight}"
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
            _minitouchBinaryReady = false;
            _warnedMinitouchFallback = true;
            _logger?.Warn(
                "Minitouch initialization failed; disabling and falling back to 'adb shell input'"
            );
            _logger?.Debug($"err='{ex.GetType().Name}: {ex.Message}'");
            StopMinitouchProcess();
            return false;
        }
    }

    private async Task<bool> EnsureMinitouchBinaryCoreAsync(CancellationToken cancellationToken)
    {
        var existsOutput = await ShellAsync(
                $"test -f {AppConstants.MinitouchRemotePath} "
                    + $"&& test -s {AppConstants.MinitouchRemotePath} "
                    + $"&& (test -x {AppConstants.MinitouchRemotePath} || chmod 755 {AppConstants.MinitouchRemotePath}) "
                    + "&& echo 1",
                cancellationToken
            )
            .ConfigureAwait(false);
        if (existsOutput.Trim().Equals("1", StringComparison.Ordinal))
        {
            _minitouchBinaryReady = true;
            _logger?.Debug(
                $"Minitouch binary already present remote='{AppConstants.MinitouchRemotePath}'"
            );
            return true;
        }

        var localMinitouchBinaryPath = Vision.ResolveAssetFile(
            Path.Combine(AppConstants.MinitouchAssetsDirectory, "minitouch")
        );
        if (!File.Exists(localMinitouchBinaryPath))
        {
            _minitouchBinaryReady = false;
            if (!_warnedMissingMinitouch)
            {
                _warnedMissingMinitouch = true;
                _warnedMinitouchFallback = true;
                _logger?.Warn(
                    "Local minitouch binary missing; disabling and falling back to 'adb shell input'"
                );
                _logger?.Debug($"expectedPath='{localMinitouchBinaryPath}'");
            }
            return false;
        }

        _logger?.Debug(
            $"Pushing minitouch binary local='{localMinitouchBinaryPath}' temp='{MinitouchTempRemotePath}' dest='{AppConstants.MinitouchRemotePath}'"
        );
        await RunAsync(
                DeviceArguments("push", localMinitouchBinaryPath, MinitouchTempRemotePath),
                cancellationToken
            )
            .ConfigureAwait(false);
        await RunAsync(
                DeviceArguments(
                    "shell",
                    $"(cp {MinitouchTempRemotePath} {AppConstants.MinitouchRemotePath} 2>/dev/null "
                        + $"|| test -x {AppConstants.MinitouchRemotePath}) "
                        + $"&& chmod 755 {AppConstants.MinitouchRemotePath}; "
                        + $"status=$?; rm -f {MinitouchTempRemotePath}; exit $status"
                ),
                cancellationToken
            )
            .ConfigureAwait(false);
        _minitouchBinaryReady = true;
        _logger?.Debug($"Installed minitouch binary dest='{AppConstants.MinitouchRemotePath}'");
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

    private static int DragStepCount(int x1, int y1, int x2, int y2) =>
        Math.Max(1, Math.Max(Math.Abs(x2 - x1), Math.Abs(y2 - y1)) / 10);

    private static string DragCommands(int x1, int y1, int x2, int y2, int width, int height)
    {
        var steps = DragStepCount(x1, y1, x2, y2);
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
                $"m 0 {ToNormalized(x, width)} {ToNormalized(y, height)} {MinitouchPressure}\nc\nw {DragStepWaitMs}\n"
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
