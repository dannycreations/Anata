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
                logger.Info($"Attached to running BlueStacks instance '{config.EmulatorInstance}'");
                logger.Debug($"host=0x{host:X} client={width}x{height}");
                attached = true;
            }
            else
            {
                attached = false;
                if (!File.Exists(config.EmulatorPath))
                {
                    logger.Error($"BlueStacks executable not found: '{config.EmulatorPath}'");
                    logger.Debug(
                        $"instance='{config.EmulatorInstance}' hint='fix EmulatorPath in config.ini'"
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

        if (
            attached
            && !await WaitForAdbConnectionAsync(
                    Stopwatch.StartNew(),
                    onPoll: null,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return false;
        }

        if (!await WaitForBootAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (!await InitiateLayoutAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // Disable Android window, transition, and animator scales once per launch/attach so guest UI
        // transitions avoid extra CPU/GPU work across concurrent instances.
        logger.Debug("Disabling Android system animations");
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
                    () =>
                        TryProbeAsync(
                            async attemptTimeoutMs =>
                            {
                                var output = await device
                                    .ShellAsync(
                                        "getprop sys.boot_completed",
                                        attemptTimeoutMs,
                                        cancellationToken
                                    )
                                    .ConfigureAwait(false);
                                return output.TrimStart().StartsWith('1');
                            },
                            timer,
                            AppConstants.Timeout5Ms,
                            AppConstants.TimeoutMs,
                            "Android boot probe",
                            cancellationToken
                        ),
                    "Android boot",
                    timer,
                    cancellationToken,
                    pollMs: AppConstants.Delay3Ms
                )
                .ConfigureAwait(false)
        )
        {
            return false;
        }

        logger.Debug($"Android boot completed elapsed={timer.Elapsed.TotalSeconds:0.0}s");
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
                logger.Error($"Invalid emulator client size {width}x{height} (expected >= 2x2)");
                logger.Debug($"instance='{config.EmulatorInstance}' action=abortStartup");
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

            if (timer.ElapsedMilliseconds >= AppConstants.Timeout5Ms)
            {
                break;
            }

            logger.Warn($"Display verification failed ({width}x{height}); rebooting instance");
            logger.Debug(
                $"expected={AppConstants.ScreenWidth}x{AppConstants.ScreenHeight} elapsed={timer.Elapsed.TotalSeconds:0.0}s/{AppConstants.Timeout5Ms / 1000}s"
            );
            if (!File.Exists(config.EmulatorPath))
            {
                logger.Error(
                    $"BlueStacks executable not found for reboot: '{config.EmulatorPath}'"
                );
                logger.Debug($"instance='{config.EmulatorInstance}'");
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
            $"Failed to reach target resolution {AppConstants.ScreenWidth}x{AppConstants.ScreenHeight}"
        );
        logger.Debug(
            $"lastSize={lastWidth}x{lastHeight} elapsed={timer.Elapsed.TotalSeconds:0.0}s limit={AppConstants.Timeout5Ms / 1000}s instance='{config.EmulatorInstance}'"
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
            $"Launching exe='{config.EmulatorPath}' args='--instance {config.EmulatorInstance}' timeoutMs={AppConstants.Timeout5Ms}"
        );

        var foregroundLocked = BlueStacksWindow.LockForeground();
        try
        {
            using var launchedProcess = ProcessRunner.StartInBackground(
                config.EmulatorPath,
                ["--instance", config.EmulatorInstance]
            );

            // Both waits share this timer: window and ADB together must finish within Timeout5Ms.
            var timer = Stopwatch.StartNew();
            var exitedWithError = false;
            var warnedEarlyExit = false;
            var windowReady = await WaitUntilAsync(
                    () =>
                    {
                        var windowFound = BlueStacksWindow.TryGetClient(
                            config.EmulatorInstance,
                            out _,
                            out _,
                            out _
                        );
                        BlueStacksWindow.SendInstanceWindowsToBackground(
                            config.EmulatorInstance,
                            launchedProcess.ProcessId
                        );
                        if (windowFound)
                        {
                            return Task.FromResult(true);
                        }

                        if (launchedProcess.HasExited)
                        {
                            var exitCode = launchedProcess.ExitCode;
                            if (exitCode != 0)
                            {
                                logger.Error($"BlueStacks launcher exited with code {exitCode}");
                                logger.Debug($"instance='{config.EmulatorInstance}'");
                                exitedWithError = true;
                                return Task.FromResult(true);
                            }

                            if (!warnedEarlyExit)
                            {
                                warnedEarlyExit = true;
                                logger.Warn(
                                    "BlueStacks launcher exited early (exit=0) before window appeared; continuing to wait"
                                );
                                logger.Debug($"timeoutMs={AppConstants.Timeout5Ms}");
                            }
                        }

                        return Task.FromResult(false);
                    },
                    "emulator window",
                    timer,
                    cancellationToken,
                    pollMs: AppConstants.DelayMs
                )
                .ConfigureAwait(false);
            if (!windowReady)
            {
                try
                {
                    var pids = BlueStacksWindow.FindInstanceProcessIds(config.EmulatorInstance);
                    logger.Debug($"matchingPids=[{string.Join(", ", pids)}]");
                }
                catch (Exception ex)
                {
                    logger.Debug(
                        $"Could not enumerate BlueStacks processes err='{ex.GetType().Name}: {ex.Message}'"
                    );
                }
                return false;
            }
            if (exitedWithError)
            {
                return false;
            }

            if (
                !await WaitForAdbConnectionAsync(
                        timer,
                        () =>
                            BlueStacksWindow.SendInstanceWindowsToBackground(
                                config.EmulatorInstance,
                                launchedProcess.ProcessId
                            ),
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return false;
            }

            BlueStacksWindow.SendInstanceWindowsToBackground(
                config.EmulatorInstance,
                launchedProcess.ProcessId
            );
            logger.Info($"Connected to BlueStacks instance '{config.EmulatorInstance}'");
            logger.Debug($"windowAndAdbReady elapsed={timer.Elapsed.TotalSeconds:0.0}s");
            return true;
        }
        finally
        {
            if (foregroundLocked)
            {
                BlueStacksWindow.UnlockForeground();
            }
        }
    }

    private async Task<bool> WaitForAdbConnectionAsync(
        Stopwatch timer,
        Action? onPoll,
        CancellationToken cancellationToken
    )
    {
        long? offlineSinceMs = null;
        return await WaitUntilAsync(
                async () =>
                {
                    onPoll?.Invoke();

                    var resolvedSerial = BlueStacksConfig.ResolveAdbSerial(
                        config.EmulatorInstance,
                        out _
                    );
                    if (resolvedSerial is not null && device.UpdateSerial(resolvedSerial))
                    {
                        offlineSinceMs = null;
                    }

                    var connectionState = AdbConnectionState.Disconnected;
                    if (
                        !await TryProbeAsync(
                                async attemptTimeoutMs =>
                                {
                                    connectionState = await device
                                        .GetConnectionStateAsync(
                                            attemptTimeoutMs,
                                            cancellationToken
                                        )
                                        .ConfigureAwait(false);
                                    return true;
                                },
                                timer,
                                AppConstants.Timeout5Ms,
                                AppConstants.TimeoutMs,
                                "ADB connection check",
                                cancellationToken
                            )
                            .ConfigureAwait(false)
                    )
                    {
                        return false;
                    }

                    if (connectionState == AdbConnectionState.Online)
                    {
                        return true;
                    }

                    if (connectionState == AdbConnectionState.Offline)
                    {
                        var nowMs = timer.ElapsedMilliseconds;
                        if (offlineSinceMs is not { } sinceMs)
                        {
                            offlineSinceMs = nowMs;
                            logger.Debug(
                                $"ADB connection is offline; waiting {AppConstants.Delay4Ms / 1000}s before reconnect"
                            );
                            return false;
                        }

                        if (nowMs - sinceMs < AppConstants.Delay4Ms)
                        {
                            return false;
                        }

                        logger.Debug(
                            $"ADB connection stayed offline for {(nowMs - sinceMs) / 1000.0:0.0}s; disconnecting and reconnecting"
                        );
                        if (
                            !await TryProbeAsync(
                                    async attemptTimeoutMs =>
                                    {
                                        await device
                                            .DisconnectAsync(attemptTimeoutMs, cancellationToken)
                                            .ConfigureAwait(false);
                                        return true;
                                    },
                                    timer,
                                    AppConstants.Timeout5Ms,
                                    AppConstants.TimeoutMs,
                                    "ADB disconnect",
                                    cancellationToken
                                )
                                .ConfigureAwait(false)
                        )
                        {
                            offlineSinceMs = timer.ElapsedMilliseconds;
                            return false;
                        }
                    }
                    else
                    {
                        offlineSinceMs = null;
                    }

                    var connected =
                        await TryProbeAsync(
                                attemptTimeoutMs =>
                                    device.ConnectAsync(attemptTimeoutMs, cancellationToken),
                                timer,
                                AppConstants.Timeout5Ms,
                                AppConstants.Timeout3Ms,
                                "ADB connect",
                                cancellationToken
                            )
                            .ConfigureAwait(false)
                        && await TryProbeAsync(
                                attemptTimeoutMs =>
                                    device.IsConnectedAsync(attemptTimeoutMs, cancellationToken),
                                timer,
                                AppConstants.Timeout5Ms,
                                AppConstants.TimeoutMs,
                                "ADB connection check",
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                    if (!connected && connectionState == AdbConnectionState.Offline)
                    {
                        offlineSinceMs = timer.ElapsedMilliseconds;
                    }

                    return connected;
                },
                "ADB connection",
                timer,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private async Task<bool> WaitUntilAsync(
        Func<Task<bool>> isReady,
        string description,
        Stopwatch timer,
        CancellationToken cancellationToken,
        int pollMs = AppConstants.Delay3Ms,
        int timeoutMs = AppConstants.Timeout5Ms
    )
    {
        var lastLogMs = timer.ElapsedMilliseconds;
        while (!await isReady().ConfigureAwait(false))
        {
            if (timer.ElapsedMilliseconds >= timeoutMs)
            {
                logger.Error($"Timed out waiting for {description}");
                logger.Debug(
                    $"elapsed={timer.Elapsed.TotalSeconds:0.0}s limit={timeoutMs / 1000.0:0.0}s"
                );
                return false;
            }

            if (timer.ElapsedMilliseconds - lastLogMs >= AppConstants.Delay4Ms)
            {
                lastLogMs = timer.ElapsedMilliseconds;
                logger.Debug(
                    $"Still waiting for {description} elapsed={timer.Elapsed.TotalSeconds:0.0}s"
                );
            }

            await Vision.DelayAsync(pollMs, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private async Task<bool> TryProbeAsync(
        Func<int, Task<bool>> probe,
        Stopwatch timer,
        int totalTimeoutMs,
        int maxAttemptTimeoutMs,
        string label,
        CancellationToken cancellationToken
    )
    {
        var remainingMs = totalTimeoutMs - timer.ElapsedMilliseconds;
        if (remainingMs <= 0)
        {
            return false;
        }

        try
        {
            return await probe((int)Math.Min(remainingMs, maxAttemptTimeoutMs))
                .ConfigureAwait(false);
        }
        catch (DeviceOfflineException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.Debug(
                $"{label} not ready elapsed={timer.Elapsed.TotalSeconds:0.0}s err='{ex.Message}'"
            );
            return false;
        }
    }

    private async Task ConfigureWindowManagerAsync(CancellationToken cancellationToken)
    {
        logger.Debug($"Resetting Android wm size density={AppConstants.DisplayDpi} fontScale=1.0");
        await device
            .ShellAsync(
                $"wm size reset; wm density {AppConstants.DisplayDpi}; settings put system font_scale 1.0",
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
            $"pids=[{string.Join(", ", processIds)}] killed={killed} alreadyExited={alreadyExited}"
        );
        BlueStacksWindow.InvalidateProcessCache(config.EmulatorInstance);
    }

    private async Task<bool> RebootSetScreenAsync(CancellationToken cancellationToken)
    {
        await ConfigureWindowManagerAsync(cancellationToken).ConfigureAwait(false);
        CloseInstance(cancellationToken);
        await Vision.DelayAsync(AppConstants.Delay3Ms, cancellationToken).ConfigureAwait(false);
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

        var timer = Stopwatch.StartNew();
        var started = await WaitUntilAsync(
                () =>
                    TryProbeAsync(
                        attemptTimeoutMs =>
                            device.IsGameRunningAsync(attemptTimeoutMs, cancellationToken),
                        timer,
                        AppConstants.Timeout3Ms,
                        AppConstants.TimeoutMs,
                        "Game startup check",
                        cancellationToken
                    ),
                "Game startup",
                timer,
                cancellationToken,
                timeoutMs: AppConstants.Timeout3Ms
            )
            .ConfigureAwait(false);
        if (started)
        {
            logger.Debug($"Game process confirmed running pkg={AppConstants.GamePackage}");
        }
        return started;
    }
}
