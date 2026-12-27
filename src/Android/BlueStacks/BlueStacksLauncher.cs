using System.Diagnostics;
using Anata.Config;
using Anata.Core;

namespace Anata.Android;

internal sealed class BlueStacksLauncher(
    Logger logger,
    AppConfig config,
    AdbDevice device,
    BlueStacksResolution resolution,
    BlueStacksConfig configEditor
)
{
    private const int LaunchTimeoutMilliseconds = 120_000;

    private const int LayoutTimeoutMilliseconds = LaunchTimeoutMilliseconds * 2;

    private const int BootPollMilliseconds = 5000;

    private const int LaunchPollMilliseconds = 1000;

    private const int GameLaunchWaitMilliseconds = 15000;

    private const int LaunchLogEveryPolls = 10;

    private const int RebootDelayMilliseconds = 1000;

    private static readonly SemaphoreSlim LaunchGate = new(1, 1);

    public async Task<bool> EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        bool attached;
        await AcquireLaunchGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (
                BlueStacksWindow.TryGetClient(
                    config.EmulatorInstance,
                    out var width,
                    out var height,
                    out var host
                )
            )
            {
                await device.StartServerAsync(cancellationToken).ConfigureAwait(false);
                await device.ConnectAsync(cancellationToken).ConfigureAwait(false);
                logger.Info($"Attached to running BlueStacks instance '{config.EmulatorInstance}'");
                logger.Debug($"host=0x{host:X} client={width}x{height}");
                attached = true;
            }
            else
            {
                attached = false;
                if (!File.Exists(config.EmulatorPath))
                {
                    logger.Error(
                        $"BlueStacks executable not found path='{config.EmulatorPath}' instance='{config.EmulatorInstance}'; fix EmulatorPath in config.ini"
                    );
                    return false;
                }

                if (!configEditor.EnsureConfiguration())
                {
                    return false;
                }

                logger.Info($"Starting BlueStacks instance '{config.EmulatorInstance}'");
                if (!await StartAndWaitCoreAsync(cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }
        finally
        {
            LaunchGate.Release();
        }

        if (!attached && !await WaitForBootAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (!await InitiateLayoutAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // Disable Android window, transition, and animator scales once per launch/attach so guest UI
        // transitions avoid extra CPU/GPU work across concurrent instances.
        logger.Debug($"Disabling Android system animations instance='{config.EmulatorInstance}'");
        await device
            .ShellAsync(
                "settings put global window_animation_scale 0; "
                    + "settings put global transition_animation_scale 0; "
                    + "settings put global animator_duration_scale 0",
                cancellationToken
            )
            .ConfigureAwait(false);

        await device.EnsureMinitouchBinaryAsync(cancellationToken).ConfigureAwait(false);

        return await LaunchGameAndWaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task AcquireLaunchGateAsync(CancellationToken cancellationToken)
    {
        if (LaunchGate.Wait(0, cancellationToken))
        {
            return;
        }

        logger.Info("Waiting for another instance launch to finish");
        logger.Debug($"blockedInstance='{config.EmulatorInstance}' gate=LaunchGate");
        await LaunchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> WaitForBootAsync(CancellationToken cancellationToken)
    {
        logger.Info("Waiting for Android boot");
        var timer = Stopwatch.StartNew();
        if (
            !await WaitUntilAsync(
                    async () =>
                    {
                        var output = await device
                            .ShellAsync("getprop sys.boot_completed", cancellationToken)
                            .ConfigureAwait(false);
                        return output.TrimStart().StartsWith('1');
                    },
                    "Android boot",
                    timer,
                    cancellationToken,
                    pollMs: BootPollMilliseconds,
                    logEveryPolls: 2
                )
                .ConfigureAwait(false)
        )
        {
            return false;
        }

        logger.Debug($"sys.boot_completed=1 elapsed={timer.Elapsed.TotalSeconds:0.0}s");
        return true;
    }

    private async Task<bool> InitiateLayoutAsync(CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        var lastWidth = 0;
        var lastHeight = 0;
        while (true)
        {
            (var width, var height) = await resolution
                .ResizeToClientSizeAsync(cancellationToken)
                .ConfigureAwait(false);
            lastWidth = width;
            lastHeight = height;

            if (width < 2 || height < 2)
            {
                logger.Error(
                    $"Invalid emulator client size instance='{config.EmulatorInstance}' size={width}x{height} (expected >= 2x2); aborting startup"
                );
                return false;
            }

            if (
                await resolution
                    .CheckScreenAsync(width, height, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                logger.Info($"Verified emulator resolution {width}x{height}");
                return true;
            }

            if (timer.ElapsedMilliseconds >= LayoutTimeoutMilliseconds)
            {
                break;
            }

            logger.Warn(
                $"Display verification failed elapsed={timer.Elapsed.TotalSeconds:0.0}s/{LayoutTimeoutMilliseconds / 1000}s client={width}x{height} expected={AndroidConstants.ScreenWidth}x{AndroidConstants.ScreenHeight}; rebooting instance to apply settings"
            );
            if (!File.Exists(config.EmulatorPath))
            {
                logger.Error(
                    $"BlueStacks executable not found path='{config.EmulatorPath}' instance='{config.EmulatorInstance}'; cannot reboot emulator"
                );
                return false;
            }
            if (!await RebootSetScreenAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
            if (!await StartAndWaitAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
            if (!await WaitForBootAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        logger.Error(
            $"Failed to reach target resolution {AndroidConstants.ScreenWidth}x{AndroidConstants.ScreenHeight} within {LayoutTimeoutMilliseconds / 1000}s lastSize={lastWidth}x{lastHeight} instance='{config.EmulatorInstance}'; game was not started"
        );
        return false;
    }

    private async Task<bool> StartAndWaitAsync(CancellationToken cancellationToken)
    {
        await AcquireLaunchGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StartAndWaitCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LaunchGate.Release();
        }
    }

    private async Task<bool> StartAndWaitCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.Debug(
            $"Launching exe='{config.EmulatorPath}' args='--instance {config.EmulatorInstance}' timeoutMs={LaunchTimeoutMilliseconds}"
        );
        using var launchedProcess = ProcessRunner.StartUnredirected(
            config.EmulatorPath,
            ["--instance", config.EmulatorInstance]
        );

        // Both waits share this timer: window and ADB together must finish within LaunchTimeoutMilliseconds.
        var timer = Stopwatch.StartNew();
        var exitedWithError = false;
        var warnedEarlyExit = false;
        var windowReady = await WaitUntilAsync(
                () =>
                {
                    if (BlueStacksWindow.TryGetClient(config.EmulatorInstance, out _, out _, out _))
                    {
                        return Task.FromResult(true);
                    }

                    if (launchedProcess.HasExited)
                    {
                        var exitCode = launchedProcess.ExitCode;
                        if (exitCode != 0)
                        {
                            logger.Error(
                                $"BlueStacks launcher exited with error instance='{config.EmulatorInstance}' exit={exitCode}"
                            );
                            exitedWithError = true;
                            return Task.FromResult(true);
                        }

                        if (!warnedEarlyExit)
                        {
                            warnedEarlyExit = true;
                            logger.Warn(
                                $"BlueStacks launcher exited early (exit=0) before window appeared instance='{config.EmulatorInstance}'; continuing to wait up to {LaunchTimeoutMilliseconds / 1000}s"
                            );
                        }
                    }

                    return Task.FromResult(false);
                },
                "emulator window",
                timer,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (!windowReady)
        {
            try
            {
                var pids = BlueStacksWindow.FindInstanceProcessIds(config.EmulatorInstance);
                logger.Debug(
                    $"Window wait timeout snapshot instance='{config.EmulatorInstance}' matchingPids=[{string.Join(", ", pids)}]"
                );
            }
            catch (Exception ex)
            {
                logger.Debug(
                    $"Could not enumerate BlueStacks processes on timeout err='{ex.GetType().Name}: {ex.Message}'"
                );
            }
            return false;
        }
        if (exitedWithError)
        {
            return false;
        }

        await device.ConnectAsync(cancellationToken).ConfigureAwait(false);

        if (
            !await WaitUntilAsync(
                    () => device.IsConnectedAsync(cancellationToken),
                    "ADB connection",
                    timer,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return false;
        }

        logger.Info($"Connected to BlueStacks instance '{config.EmulatorInstance}'");
        logger.Debug($"Window and ADB ready elapsed={timer.Elapsed.TotalSeconds:0.0}s");
        return true;
    }

    private async Task<bool> WaitUntilAsync(
        Func<Task<bool>> isReady,
        string description,
        Stopwatch timer,
        CancellationToken cancellationToken,
        int pollMs = LaunchPollMilliseconds,
        int timeoutMs = LaunchTimeoutMilliseconds,
        int logEveryPolls = LaunchLogEveryPolls
    )
    {
        var pollCount = 0;
        while (!await isReady().ConfigureAwait(false))
        {
            if (timer.ElapsedMilliseconds > timeoutMs)
            {
                logger.Error(
                    $"Timed out waiting for {description} elapsed={timer.Elapsed.TotalSeconds:0.0}s limit={timeoutMs / 1000.0:0.0}s polls={pollCount}"
                );
                return false;
            }

            if (++pollCount % logEveryPolls == 0)
            {
                logger.Debug(
                    $"Still waiting for {description} elapsed={timer.Elapsed.TotalSeconds:0.0}s polls={pollCount}"
                );
            }

            await Vision.DelayAsync(pollMs, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private async Task ConfigureWindowManagerAsync(CancellationToken cancellationToken)
    {
        logger.Debug(
            $"Resetting Android wm size, setting density={AndroidConstants.DisplayDpi} font_scale=1.0"
        );
        await device
            .ShellAsync(
                $"wm size reset; wm density {AndroidConstants.DisplayDpi}; settings put system font_scale 1.0",
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    public void CloseInstance(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.EmulatorInstance))
        {
            return;
        }

        var processIds = BlueStacksWindow.FindInstanceProcessIds(config.EmulatorInstance);
        if (processIds.Length == 0)
        {
            logger.Debug(
                $"No running BlueStacks processes matched instance='{config.EmulatorInstance}'"
            );
            BlueStacksWindow.InvalidateProcessCache(config.EmulatorInstance);
            return;
        }

        logger.Info($"Closing BlueStacks instance '{config.EmulatorInstance}'");
        var killed = 0;
        var alreadyExited = 0;

        foreach (var processId in processIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using Process process = Process.GetProcessById(processId);
                ProcessRunner.KillProcess(process);
                killed++;
            }
            catch (ArgumentException)
            {
                alreadyExited++;
            }
        }

        logger.Debug(
            $"Target pids=[{string.Join(", ", processIds)}] killed={killed} alreadyExited={alreadyExited}"
        );
        BlueStacksWindow.InvalidateProcessCache(config.EmulatorInstance);
    }

    private async Task<bool> RebootSetScreenAsync(CancellationToken cancellationToken)
    {
        await ConfigureWindowManagerAsync(cancellationToken).ConfigureAwait(false);
        CloseInstance(cancellationToken);
        await Vision.DelayAsync(RebootDelayMilliseconds, cancellationToken).ConfigureAwait(false);
        return configEditor.SetConfiguration();
    }

    private async Task<bool> LaunchGameAndWaitAsync(CancellationToken cancellationToken)
    {
        logger.Info("Launching the game");
        await device.StopGameAsync(cancellationToken).ConfigureAwait(false);

        if (!await device.LaunchGameAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var started = await WaitUntilAsync(
                () => device.IsGameRunningAsync(cancellationToken),
                "Game startup",
                Stopwatch.StartNew(),
                cancellationToken,
                timeoutMs: GameLaunchWaitMilliseconds
            )
            .ConfigureAwait(false);
        if (started)
        {
            logger.Debug($"Game process confirmed running pkg={AndroidConstants.GamePackage}");
        }
        return started;
    }
}
