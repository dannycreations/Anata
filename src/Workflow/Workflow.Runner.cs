using System.Diagnostics;
using Anata.Android;
using Anata.Catalog;
using Anata.Config;
using Anata.Core;

namespace Anata.Workflow;

internal enum ObstacleCheckOutcome
{
    Cleared,
    Waiting,
    EndBattle,
    Restart,
}

internal static class WorkflowRunner
{
    internal static (
        AppConfig Config,
        string Directory,
        string AdbPath,
        string AdbSerial
    ) LoadResolved(string name, Action<string>? onWarning = null)
    {
        var (config, directory) = ProfileManager.Load(name, updateDefaultProfile: false, onWarning);
        var (adbPath, adbSerial) = ResolveConnection(config);
        return (config, directory, adbPath, adbSerial);
    }

    internal static (string AdbPath, string AdbSerial) ResolveConnection(
        AppConfig config,
        string? adbPath = null,
        string? serial = null
    )
    {
        ArgumentNullException.ThrowIfNull(config);
        string? failureReason = null;
        var resolvedSerial = serial
            ?? BlueStacksConfig.ResolveAdbSerial(config.EmulatorInstance, out failureReason)
            ?? throw new InvalidOperationException(
                $"Could not resolve ADB serial for emulator instance '{config.EmulatorInstance}': {failureReason}."
            );
        return (adbPath ?? config.AdbPath, resolvedSerial);
    }

    internal static async Task<ObstacleCheckOutcome> HandleObstaclesOnceAsync(
        Logger logger,
        AppConfig config,
        AppState state,
        AdbDevice device,
        Vision vision,
        CancellationToken cancellationToken
    )
    {
        var engine = new WorkflowEngine();
        var obstacles = new ObstacleHandler();
        var chests = new ChestHandler();
        var network = new NetworkHandler();
        var battleOptions = new BattleOptionsHandler(new BattleOptionsState());

        obstacles.Register(engine);
        chests.Register(engine);
        network.Register(engine);
        battleOptions.Register(engine);
        EndBattleHandler.Register(engine);

        var ctx = new WorkflowContext(
            logger,
            config,
            state,
            device,
            vision,
            builderBase: false,
            runOnce: false
        );

        Stopwatch? modalTimer = null;
        while (!state.ShouldStop(cancellationToken))
        {
            var (matched, delayMs) = await engine
                .StepAsync(ctx, cancellationToken)
                .ConfigureAwait(false);
            NotifyRuleAbsent(matched, network, obstacles, logger);

            if (matched is null)
            {
                return ObstacleCheckOutcome.Cleared;
            }

            if (matched.Priority == WorkflowPriority.Fatal || state.Restart)
            {
                return ObstacleCheckOutcome.Restart;
            }

            if (matched.Priority is WorkflowPriority.Network or WorkflowPriority.LiveReplay)
            {
                return ObstacleCheckOutcome.Waiting;
            }

            if (matched.Priority == WorkflowPriority.EndBattle)
            {
                return ObstacleCheckOutcome.EndBattle;
            }

            if (matched.Priority == WorkflowPriority.Chest)
            {
                if (!chests.IsActive)
                {
                    return ObstacleCheckOutcome.Cleared;
                }

                await Vision.DelayAsync(delayMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            modalTimer ??= Stopwatch.StartNew();
            if (modalTimer.ElapsedMilliseconds >= AppConstants.TimeoutMs)
            {
                logger.Warn("Obstacles unresolved during check; requesting restart");
                logger.Debug($"limit={AppConstants.TimeoutMs / 1000}s");
                state.Restart = true;
                return ObstacleCheckOutcome.Restart;
            }

            await Vision.DelayAsync(delayMs, cancellationToken).ConfigureAwait(false);
        }

        return ObstacleCheckOutcome.Cleared;
    }

    internal static async Task<int> RunProfileAsync(
        Logger logger,
        AppConfig config,
        bool runOnce,
        bool builderBase,
        CancellationToken cancellationToken,
        AppState? appState = null,
        string? adbPathOverride = null,
        string? serialOverride = null,
        Action? onCycleReturnedHome = null,
        Action<VillageResources>? onVillageResourcesUpdated = null,
        Action<MatchMode?, EndBattleResult>? onAttackLogged = null,
        Action? onBaseSkipped = null
    )
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);

        var (adbPath, adbSerial) = ResolveConnection(config, adbPathOverride, serialOverride);
        logger.Debug(
            $"Session env date={DateTime.Now:yyyy-MM-dd} os='{Environment.OSVersion}' runtime='{Environment.Version}' arch={(Environment.Is64BitProcess ? "x64" : "x86")}"
        );
        logger.Debug(
            $"Connection instance='{config.EmulatorInstance}' serial={adbSerial} adb='{adbPath}' emulator='{config.EmulatorPath}'"
        );

        if (
            !builderBase
            && !WorkflowContext.IsModeEnabled(config, MatchMode.DeadBase)
            && !WorkflowContext.IsModeEnabled(config, MatchMode.LiveBase)
        )
        {
            logger.Error(
                "Both Dead Base and Live Base are disabled in AttackTypeEnable; stopping session"
            );
            return 0;
        }

        var state = appState ?? new AppState();
        using var device = new AdbDevice(adbPath, adbSerial, logger);
        using var vision = new Vision(device, pauseState: state, logger: logger);
        var configEditor = new BlueStacksConfig(logger, config);
        var resolution = new BlueStacksResolution(logger, config, device, configEditor);
        var launcher = new BlueStacksLauncher(logger, config, device, resolution, configEditor);

        var engine = new WorkflowEngine();
        var obstacles = new ObstacleHandler();
        var chests = new ChestHandler();
        var network = new NetworkHandler();
        var elixirCart = new ElixirCartHandler();
        var battleOptions = new BattleOptionsHandler(new BattleOptionsState());
        var homeVillageWorkflow = new HomeVillageWorkflow(battleOptions);
        battleOptions.Attach(homeVillageWorkflow);
        var builderBaseWorkflow = new BuilderBaseWorkflow();
        var village = new VillageHandler(elixirCart);

        obstacles.Register(engine);
        chests.Register(engine);
        network.Register(engine);
        elixirCart.Register(engine);
        battleOptions.Register(engine);
        EndBattleHandler.Register(engine);
        // Register battle/navigation before village screens, and SearchingForOpponents last,
        // because all gameplay rules share WorkflowPriority.Gameplay.
        homeVillageWorkflow.Register(engine);
        builderBaseWorkflow.Register(engine);
        village.Register(engine);
        homeVillageWorkflow.RegisterWaiting(engine);

        var ctx = new WorkflowContext(
            logger,
            config,
            state,
            device,
            vision,
            builderBase,
            runOnce,
            onCycleReturnedHome: () =>
            {
                if (builderBase)
                {
                    elixirCart.RecordCompletedCycle(logger);
                }

                onCycleReturnedHome?.Invoke();
            },
            onVillageResourcesUpdated: onVillageResourcesUpdated,
            onAttackLogged: onAttackLogged,
            onBaseSkipped: onBaseSkipped
        );

        return await RunWithRecoveryAsync(
                ctx,
                engine,
                network,
                obstacles,
                device,
                launcher,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private static void NotifyRuleAbsent(
        ScreenRule? matched,
        NetworkHandler network,
        ObstacleHandler obstacles,
        Logger logger
    )
    {
        if (matched?.Priority != WorkflowPriority.Network)
        {
            network.OnAbsent(logger);
        }

        if (matched is not null && matched.Priority > WorkflowPriority.LiveReplay)
        {
            obstacles.OnLiveReplayAbsent(logger);
        }
    }

    private static async Task<int> RunWithRecoveryAsync(
        WorkflowContext ctx,
        WorkflowEngine engine,
        NetworkHandler network,
        ObstacleHandler obstacles,
        AdbDevice device,
        BlueStacksLauncher launcher,
        CancellationToken cancellationToken
    )
    {
        var logger = ctx.Logger;
        try
        {
            while (true)
            {
                try
                {
                    if (!await launcher.EnsureRunningAsync(cancellationToken).ConfigureAwait(false))
                    {
                        logger.Error("Aborting session because startup failed");
                        return 1;
                    }

                    await RunSessionAsync(ctx, engine, network, obstacles, cancellationToken)
                        .ConfigureAwait(false);

                    if (cancellationToken.IsCancellationRequested)
                    {
                        logger.Info("Run cancelled");
                        return 1;
                    }

                    logger.Info("Run finished");
                    if (ctx.RunOnce)
                    {
                        await StopGameAndEmulatorAsync(logger, device, launcher)
                            .ConfigureAwait(false);
                    }

                    return 0;
                }
                catch (DeviceOfflineException ex)
                {
                    logger.Warn("Emulator went offline; resetting ADB and restarting instance");
                    logger.Debug($"reason='{ex.Message}' retryDelayMs={AppConstants.Delay3Ms}");
                    await device.ResetAsync(cancellationToken).ConfigureAwait(false);
                    launcher.CloseInstance(cancellationToken);
                    engine.ResetAllForRestart(ctx);
                    await Vision
                        .DelayAsync(AppConstants.Delay3Ms, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            logger.Info("Run cancelled");
            return 1;
        }
        catch (Exception ex)
        {
            logger.Error("Unhandled exception terminated session", ex);
            return 1;
        }
    }

    private static async Task RunSessionAsync(
        WorkflowContext ctx,
        WorkflowEngine engine,
        NetworkHandler network,
        ObstacleHandler obstacles,
        CancellationToken cancellationToken
    )
    {
        var mode = ctx.BuilderBase ? "Builder Base" : "Home Village";
        ctx.Logger.Info(
            $"Starting {mode} session ({(ctx.RunOnce ? "single cycle" : "continuous")})"
        );

        ctx.State.RunState = true;
        ctx.State.Restart = false;
        ctx.SessionComplete = false;
        ctx.ReturningHomeAfterRun = false;
        ctx.ReturningHomeComplete = false;
        ctx.TargetBuilderBase = ctx.BuilderBase;

        void OnStepCompleted(ScreenRule? matched) =>
            NotifyRuleAbsent(matched, network, obstacles, ctx.Logger);

        try
        {
            await engine
                .RunLoopAsync(ctx, () => ctx.SessionComplete, OnStepCompleted, cancellationToken)
                .ConfigureAwait(false);

            if (ctx.BuilderBase && ctx.State.RunState && !cancellationToken.IsCancellationRequested)
            {
                ctx.Logger.Info("Returning to Home Village");
                ctx.ReturningHomeAfterRun = true;
                ctx.ReturningHomeComplete = false;
                ctx.TargetBuilderBase = false;
                ctx.SessionComplete = false;

                await engine
                    .RunLoopAsync(
                        ctx,
                        () => ctx.ReturningHomeComplete,
                        OnStepCompleted,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            ctx.State.RunState = false;
        }
    }

    private static async Task StopGameAndEmulatorAsync(
        Logger logger,
        AdbDevice device,
        BlueStacksLauncher launcher
    )
    {
        logger.Info("Stopping game and closing emulator (--once)");

        try
        {
            await device.StopGameAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.Warn($"Failed to stop game cleanly err='{ex.GetType().Name}: {ex.Message}'");
        }

        try
        {
            launcher.CloseInstance(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.Warn(
                $"Failed to close emulator cleanly err='{ex.GetType().Name}: {ex.Message}'"
            );
        }
    }
}
