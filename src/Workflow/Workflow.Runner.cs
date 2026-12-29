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
        var chests = new ChestHandler();
        var network = new NetworkHandler();
        var battleOptions = new BattleOptionsHandler(new BattleOptionsState());

        ObstacleHandler.Register(engine);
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
            if (matched?.Priority != WorkflowPriority.Network)
            {
                network.OnAbsent(logger);
            }

            if (matched is null)
            {
                return ObstacleCheckOutcome.Cleared;
            }

            if (matched.Priority == WorkflowPriority.Fatal || state.Restart)
            {
                return ObstacleCheckOutcome.Restart;
            }

            if (matched.Priority == WorkflowPriority.Network)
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
                logger.Warn(
                    $"Obstacles unresolved after {AppConstants.TimeoutMs / 1000}s; requesting restart"
                );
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
            $"Session env date={DateTime.Now:yyyy-MM-dd} os='{Environment.OSVersion}' runtime='{Environment.Version}' arch={(Environment.Is64BitProcess ? "x64" : "x86")} expectedDisplay={AppConstants.ScreenWidth}x{AppConstants.ScreenHeight}@{AppConstants.DisplayDpi}dpi/{AppConstants.DisplayFps}fps protectY={ScreenCatalog.AttackBarProtectY} root='{AppConfig.RootDirectory}'"
        );
        logger.Debug(
            $"Connection instance='{config.EmulatorInstance}' serial={adbSerial} adb='{adbPath}' emulator='{config.EmulatorPath}'"
        );
        logger.Debug(
            $"Config mode={(builderBase ? "BuilderBase" : "HomeVillage")} configBB={config.BuilderBase} once={runOnce} script='{config.AttackScriptPath}' battleOptions={config.BattleOptionsMonitoring} attackTypes=[{string.Join(',', config.AttackTypeEnable)}] matchType=[{string.Join(',', config.FilterMatchType)}] minG=[{string.Join(',', config.FilterMinGold)}] minE=[{string.Join(',', config.FilterMinElixir)}] minDE=[{string.Join(',', config.FilterMinDarkElixir)}] minCollectors={config.CollectorMatchesMin} stopNoLoot={config.StopAtkNoLootEnable}({config.StopAtkNoLootTime}s) stopNoRes={config.StopAtkNoResources} stop1Star={config.StopAtkOneStar} stop2Star={config.StopAtkTwoStars} stopPctHigh={config.StopAtkPctHigherEnable}({config.StopAtkPctHigherAmt}%) stopPctStall={config.StopAtkPctNoChangeEnable}({config.StopAtkPctNoChangeTime}s) logDays={config.LogRetentionDays} logMaxMb={config.LogMaxSizeMb}"
        );

        if (
            !builderBase
            && !WorkflowContext.IsModeEnabled(config, MatchMode.DeadBase)
            && !WorkflowContext.IsModeEnabled(config, MatchMode.LiveBase)
        )
        {
            logger.Error(
                "Both Dead Base and Live Base modes are disabled in AttackTypeEnable; stopping session"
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
        var chests = new ChestHandler();
        var network = new NetworkHandler();
        var elixirCart = new ElixirCartHandler();
        var battleOptions = new BattleOptionsHandler(new BattleOptionsState());
        var homeVillage = new HomeVillageWorkflow(battleOptions);
        battleOptions.Attach(homeVillage);
        var builderBaseWorkflow = new BuilderBaseWorkflow();
        var village = new VillageHandler(elixirCart);

        ObstacleHandler.Register(engine);
        chests.Register(engine);
        network.Register(engine);
        elixirCart.Register(engine);
        battleOptions.Register(engine);
        EndBattleHandler.Register(engine);
        homeVillage.Register(engine);
        builderBaseWorkflow.Register(engine);
        village.Register(engine);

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

        return await RunWithRecoveryAsync(ctx, engine, network, device, launcher, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<int> RunWithRecoveryAsync(
        WorkflowContext ctx,
        WorkflowEngine engine,
        NetworkHandler network,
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
                        logger.Warn("Aborting session because emulator/game startup failed");
                        return 1;
                    }

                    await RunSessionAsync(ctx, engine, network, cancellationToken)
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
                    logger.Warn(
                        $"Emulator went offline ({ex.Message}); resetting ADB streams, closing instance, retrying in {AppConstants.Delay3Ms}ms"
                    );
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

        void OnStepCompleted(ScreenRule? matched)
        {
            if (matched?.Priority != WorkflowPriority.Network)
            {
                network.OnAbsent(ctx.Logger);
            }
        }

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
