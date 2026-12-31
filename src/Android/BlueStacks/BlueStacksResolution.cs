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
    public async Task<bool> CheckScreenAsync(
        int clientWidth,
        int clientHeight,
        CancellationToken cancellationToken = default
    )
    {
        if (clientWidth != AppConstants.ScreenWidth || clientHeight != AppConstants.ScreenHeight)
        {
            logger.Warn(
                $"Client size mismatch: got {clientWidth}x{clientHeight}, expected {AppConstants.ScreenWidth}x{AppConstants.ScreenHeight}"
            );
            return false;
        }

        if (!configEditor.CheckConfiguration())
        {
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
            logger.Warn($"Android font_scale mismatch: got {scale}, expected 1.0");
            logger.Debug($"raw='{fontScale.Trim()}'");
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
        const int targetWidth = AppConstants.ScreenWidth;
        const int targetHeight = AppConstants.ScreenHeight;
        var timer = Stopwatch.StartNew();
        var zoomPreResized = false;
        var resizeAttempt = 0;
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
            if (timer.ElapsedMilliseconds >= AppConstants.TimeoutMs)
            {
                return false;
            }

            await Vision.DelayAsync(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);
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
                    $"Resize attempt={attempt + 1} clientUnavailable actual={width}x{height} host=0x{host:X} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{AppConstants.TimeoutMs / 1000}s"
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
                    $"Resize attempt={attempt + 1} getWindowRectFailed host=0x{host:X} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{AppConstants.TimeoutMs / 1000}s"
                );
                if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
                {
                    break;
                }
                continue;
            }

            if (!zoomPreResized)
            {
                zoomPreResized = true;
                logger.Debug(
                    $"Resizing emulator window client={width}x{height} target={targetWidth}x{targetHeight} timeoutMs={AppConstants.TimeoutMs}"
                );
                if (
                    await ZoomPreResizeAsync(
                            host,
                            width,
                            height,
                            windowWidth,
                            windowHeight,
                            cancellationToken
                        )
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

                    if (
                        !BlueStacksWindow.TryGetSize(
                            host,
                            client: false,
                            out windowWidth,
                            out windowHeight
                        )
                    )
                    {
                        logger.Debug(
                            $"Resize attempt={attempt + 1} getWindowRectFailed host=0x{host:X} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{AppConstants.TimeoutMs / 1000}s"
                        );
                        if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
                        {
                            break;
                        }
                        continue;
                    }
                }
            }

            var currentResizeAttempt = resizeAttempt++;
            (int Width, int Height)? clientSize =
                currentResizeAttempt == 0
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
                    currentResizeAttempt,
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
                    $"Aborting window resize: computed outer size {targetWindowWidth}x{targetWindowHeight} is under 100px"
                );
                logger.Debug($"client={width}x{height} outer={windowWidth}x{windowHeight}");
                return (width, height);
            }

            if (expectControlResize)
            {
                BlueStacksWindow.ResizeWindow(host, targetWindowWidth - 2, targetWindowHeight - 2);
            }

            if (!BlueStacksWindow.ResizeWindow(host, targetWindowWidth, targetWindowHeight))
            {
                logger.Warn($"SetWindowPos failed on resize attempt {attempt + 1}");
                logger.Debug(
                    $"targetOuter={targetWindowWidth}x{targetWindowHeight} host=0x{host:X} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{AppConstants.TimeoutMs / 1000}s"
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
                await WaitForClientResizeAsync(timer, width, height, cancellationToken)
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
                $"Resize attempt={attempt + 1} requestedOuter={targetWindowWidth}x{targetWindowHeight} nudge={expectControlResize} gotClient={width}x{height} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{AppConstants.TimeoutMs / 1000}s"
            );
            if (!await DelayOrTimeoutAsync().ConfigureAwait(false))
            {
                break;
            }
        }

        logger.Warn($"Window resize timed out after {timer.Elapsed.TotalSeconds:0.0}s");
        logger.Debug(
            $"lastClient={lastWidth}x{lastHeight} target={targetWidth}x{targetHeight} limit={AppConstants.TimeoutMs / 1000}s"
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
                AppConstants.ScreenWidth + windowWidth - client.Width,
                AppConstants.ScreenHeight + windowHeight - client.Height,
                true
            );
        }

        var adjustX = AppConstants.ScreenWidth - width;
        var adjustY = AppConstants.ScreenHeight - height;
        var expectControlResize = true;

        if (attempt == 2)
        {
            expectControlResize = false;
            if (height == AppConstants.ScreenHeight || width != AppConstants.ScreenWidth)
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
        int windowWidth,
        int windowHeight,
        CancellationToken cancellationToken
    )
    {
        var zoom =
            (
                (double)AppConstants.ScreenWidth / Math.Max(1, width)
                + (double)AppConstants.ScreenHeight / Math.Max(1, height)
            ) / 2.0;
        var applied = BlueStacksWindow.ResizeWindow(
            host,
            (int)(windowWidth * zoom),
            (int)(windowHeight * zoom)
        );
        if (applied)
        {
            await Vision.DelayAsync(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);
        }
        return applied;
    }

    private async Task WaitForClientResizeAsync(
        Stopwatch timer,
        int previousWidth,
        int previousHeight,
        CancellationToken cancellationToken
    )
    {
        do
        {
            await Vision.DelayAsync(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);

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
        } while (timer.ElapsedMilliseconds < AppConstants.TimeoutMs);
    }
}
