using System.Diagnostics;
using System.Globalization;
using Anata.Config;
using Anata.Core;

namespace Anata.Android;

internal sealed class BlueStacksResolution(
    Logger logger,
    AppConfig config,
    AdbDevice device,
    BlueStacksConfig configEditor
)
{
    private const int ResizeTimeoutMilliseconds = 20_000;

    private const int ResizeRetryDelayMilliseconds = 250;

    private const int ClientResizePollMilliseconds = 100;

    private const int ClientResizeWaitMilliseconds = 3000;

    public async Task<bool> CheckScreenAsync(
        int clientWidth,
        int clientHeight,
        CancellationToken cancellationToken = default
    )
    {
        if (
            clientWidth != AndroidConstants.ScreenWidth
            || clientHeight != AndroidConstants.ScreenHeight
        )
        {
            logger.Warn(
                $"Client size mismatch actual={clientWidth}x{clientHeight} expected={AndroidConstants.ScreenWidth}x{AndroidConstants.ScreenHeight}"
            );
            return false;
        }

        if (!configEditor.CheckConfiguration())
        {
            logger.Warn(
                "BlueStacks config failed required display/ADB check; see preceding BlueStacksConfig debug mismatch"
            );
            return false;
        }

        var fontScale = await device
            .ShellAsync("settings get system font_scale", cancellationToken)
            .ConfigureAwait(false);
        if (
            double.TryParse(
                fontScale,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var scale
            )
            && scale > 0
            && Math.Abs(scale - 1.0) > 0.0001
        )
        {
            logger.Warn(
                $"Android font_scale mismatch actual={scale} expected=1.0 raw='{fontScale.Trim()}'"
            );
            return false;
        }

        return true;
    }

    private bool TryGetClient(out int width, out int height, out IntPtr host) =>
        BlueStacksWindow.TryGetClient(config.EmulatorInstance, out width, out height, out host);

    public async Task<(int Width, int Height)> ResizeToClientSizeAsync(
        CancellationToken cancellationToken = default
    )
    {
        const int targetWidth = AndroidConstants.ScreenWidth;
        const int targetHeight = AndroidConstants.ScreenHeight;
        var timer = Stopwatch.StartNew();
        var lastWidth = 0;
        var lastHeight = 0;
        var adjustedHeightOnAttempt2 = false;
        var resized = false;

        bool IsTargetReached(int width, int height, int attempt)
        {
            lastWidth = width;
            lastHeight = height;
            if (width != targetWidth || height != targetHeight)
            {
                return false;
            }

            if (resized)
            {
                logger.Debug(
                    $"Client size reached target={width}x{height} attempt={attempt + 1} elapsed={timer.Elapsed.TotalSeconds:0.0}s"
                );
            }
            return true;
        }

        async Task<bool> DelayOrTimeoutAsync()
        {
            if (timer.ElapsedMilliseconds >= ResizeTimeoutMilliseconds)
            {
                return false;
            }

            await Vision
                .DelayAsync(ResizeRetryDelayMilliseconds, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (
                !TryGetClient(out var width, out var height, out var host)
                || width < 2
                || height < 2
            )
            {
                lastWidth = width;
                lastHeight = height;
                logger.Debug(
                    $"Attempt {attempt + 1} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{ResizeTimeoutMilliseconds / 1000}s: client unavailable actual={width}x{height} host=0x{host:X}"
                        + (host != IntPtr.Zero ? " action=restore" : string.Empty)
                );
                if (host != IntPtr.Zero)
                {
                    BlueStacksWindow.RestoreWindow(host);
                }

                if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
                {
                    break;
                }
                continue;
            }

            if (IsTargetReached(width, height, attempt))
            {
                return (width, height);
            }

            if (attempt == 0)
            {
                logger.Debug(
                    $"Resizing emulator window client={width}x{height} target={targetWidth}x{targetHeight} timeoutMs={ResizeTimeoutMilliseconds}"
                );
                if (
                    await ZoomPreResizeAsync(host, width, height, cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    resized = true;
                    if (TryGetClient(out var zoomWidth, out var zoomHeight, out var zoomHost))
                    {
                        width = zoomWidth;
                        height = zoomHeight;
                        host = zoomHost;
                        if (IsTargetReached(width, height, attempt))
                        {
                            return (width, height);
                        }
                    }
                }
            }

            if (
                !BlueStacksWindow.TryGetSize(
                    host,
                    client: false,
                    out var windowWidth,
                    out var windowHeight
                )
            )
            {
                logger.Debug(
                    $"Attempt {attempt + 1} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{ResizeTimeoutMilliseconds / 1000}s: GetWindowRect failed host=0x{host:X}"
                );
                if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
                {
                    break;
                }
                continue;
            }

            (int Width, int Height)? clientSize =
                attempt == 0
                && BlueStacksWindow.TryGetSize(
                    host,
                    client: true,
                    out var clientWidth,
                    out var clientHeight
                )
                    ? (clientWidth, clientHeight)
                    : null;

            var (targetWindowWidth, targetWindowHeight, expectControlResize) =
                ComputeTargetWindowSize(
                    attempt,
                    width,
                    height,
                    windowWidth,
                    windowHeight,
                    clientSize,
                    ref adjustedHeightOnAttempt2
                );

            if (targetWindowWidth < 100 || targetWindowHeight < 100)
            {
                logger.Warn(
                    $"Aborting window resize: computed outer={targetWindowWidth}x{targetWindowHeight} (<100px) from client={width}x{height} outer={windowWidth}x{windowHeight}"
                );
                return (width, height);
            }

            if (expectControlResize)
            {
                BlueStacksWindow.ResizeWindow(host, targetWindowWidth - 2, targetWindowHeight - 2);
            }

            if (!BlueStacksWindow.ResizeWindow(host, targetWindowWidth, targetWindowHeight))
            {
                logger.Warn(
                    $"Attempt {attempt + 1} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{ResizeTimeoutMilliseconds / 1000}s: SetWindowPos failed targetOuter={targetWindowWidth}x{targetWindowHeight} host=0x{host:X}"
                );
                if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
                {
                    break;
                }
                continue;
            }
            resized = true;

            if (expectControlResize)
            {
                await WaitForClientResizeAsync(width, height, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!TryGetClient(out width, out height, out _))
            {
                if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
                {
                    break;
                }
                continue;
            }

            if (IsTargetReached(width, height, attempt))
            {
                return (width, height);
            }

            logger.Debug(
                $"Attempt {attempt + 1} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{ResizeTimeoutMilliseconds / 1000}s: requestedOuter={targetWindowWidth}x{targetWindowHeight} nudge={expectControlResize} gotClient={width}x{height}"
            );
            if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
            {
                break;
            }
        }

        logger.Warn(
            $"Resize timed out after {timer.Elapsed.TotalSeconds:0.0}s (limit={ResizeTimeoutMilliseconds / 1000}s) lastClient={lastWidth}x{lastHeight} target={targetWidth}x{targetHeight}"
        );
        return (lastWidth, lastHeight);
    }

    private static (
        int TargetWindowWidth,
        int TargetWindowHeight,
        bool ExpectControlResize
    ) ComputeTargetWindowSize(
        int attempt,
        int width,
        int height,
        int windowWidth,
        int windowHeight,
        (int Width, int Height)? clientSize,
        ref bool adjustedHeightOnAttempt2
    )
    {
        if (attempt == 0 && clientSize is { } client)
        {
            return (
                AndroidConstants.ScreenWidth + windowWidth - client.Width,
                AndroidConstants.ScreenHeight + windowHeight - client.Height,
                true
            );
        }

        var adjustX = AndroidConstants.ScreenWidth - width;
        var adjustY = AndroidConstants.ScreenHeight - height;
        var expectControlResize = true;

        if (attempt == 2)
        {
            expectControlResize = false;
            if (height == AndroidConstants.ScreenHeight || width != AndroidConstants.ScreenWidth)
            {
                adjustY = 0;
                adjustedHeightOnAttempt2 = false;
            }
            else
            {
                adjustX = 0;
                adjustedHeightOnAttempt2 = true;
            }
        }
        else if (attempt == 3)
        {
            if (adjustedHeightOnAttempt2)
            {
                adjustY = 0;
            }
            else
            {
                adjustX = 0;
            }
        }

        return (windowWidth + adjustX, windowHeight + adjustY, expectControlResize);
    }

    private static async Task<bool> ZoomPreResizeAsync(
        IntPtr host,
        int width,
        int height,
        CancellationToken cancellationToken
    )
    {
        if (
            !BlueStacksWindow.TryGetSize(
                host,
                client: false,
                out var windowWidth,
                out var windowHeight
            )
        )
        {
            return false;
        }

        var zoom =
            (
                (double)AndroidConstants.ScreenWidth / Math.Max(1, width)
                + (double)AndroidConstants.ScreenHeight / Math.Max(1, height)
            ) / 2.0;
        var applied = BlueStacksWindow.ResizeWindow(
            host,
            (int)(windowWidth * zoom),
            (int)(windowHeight * zoom)
        );
        if (applied)
        {
            await Vision
                .DelayAsync(ClientResizePollMilliseconds, cancellationToken)
                .ConfigureAwait(false);
        }
        return applied;
    }

    private async Task WaitForClientResizeAsync(
        int previousWidth,
        int previousHeight,
        CancellationToken cancellationToken
    )
    {
        for (
            var elapsed = 0;
            elapsed < ClientResizeWaitMilliseconds;
            elapsed += ClientResizePollMilliseconds
        )
        {
            await Vision
                .DelayAsync(ClientResizePollMilliseconds, cancellationToken)
                .ConfigureAwait(false);

            // Poll the BlueStacksApp child control directly so its dimensions match
            // previousWidth/previousHeight and ScreenWidth/ScreenHeight; PID lookup is cached.
            if (!TryGetClient(out var nextWidth, out var nextHeight, out _))
            {
                continue;
            }

            if (nextWidth != previousWidth || nextHeight != previousHeight)
            {
                break;
            }
        }
    }
}
