using System.Diagnostics;
using Anata.Android;
using Anata.Catalog;
using Anata.Config;
using Anata.Core;

namespace Anata.Workflow;

internal enum WorkflowPriority
{
    Fatal = 0,
    Network = 10,
    BattleOptions = 20,
    Chest = 30,
    ModalControl = 35,
    Modal = 40,
    EndBattle = 50,
    Battle = 60,
    Navigation = 70,
    Village = 80,
    Waiting = 90,
}

internal sealed record ScreenRule(
    string Name,
    WorkflowPriority Priority,
    Func<WorkflowContext, bool> Matches,
    Func<WorkflowContext, CancellationToken, Task<int>> HandleAsync
);

internal sealed class AttackPhase(int prepareTimeoutMs, int battleTimeoutMs)
{
    private Stopwatch? _prepareTimer;
    private long _preparePausedBaselineMs;
    private Stopwatch? _battleTimer;
    private long _battlePausedBaselineMs;

    public int PrepareTimeoutMs { get; } = prepareTimeoutMs;
    public int BattleTimeoutMs { get; } = battleTimeoutMs;
    public bool IsBattleTimerStarted => _battleTimer is not null;
    public bool IsBattleSpeedActivated { get; set; }
    public bool PrepareTimedOut { get; private set; }
    public bool BattleTimedOut { get; private set; }

    public void EnsurePrepareTimerStarted(long pausedMs = 0)
    {
        if (_prepareTimer is null && _battleTimer is null)
        {
            _prepareTimer = Stopwatch.StartNew();
            _preparePausedBaselineMs = pausedMs;
        }
    }

    public void EnsureBattleTimerStarted(long pausedMs = 0)
    {
        if (_battleTimer is null && !PrepareTimedOut)
        {
            _prepareTimer = null;
            _battleTimer = Stopwatch.StartNew();
            _battlePausedBaselineMs = pausedMs;
        }
    }

    public long GetBattleElapsedMs(long pausedMs = 0) =>
        _battleTimer is null
            ? 0L
            : WorkflowEngine.GetPauseAdjustedElapsedMs(
                _battleTimer,
                _battlePausedBaselineMs,
                pausedMs
            );

    public bool HasTimedOut(long pausedMs = 0)
    {
        if (PrepareTimedOut || BattleTimedOut)
        {
            return true;
        }

        if (
            _prepareTimer is not null
            && WorkflowEngine.GetPauseAdjustedElapsedMs(
                _prepareTimer,
                _preparePausedBaselineMs,
                pausedMs
            ) >= PrepareTimeoutMs
        )
        {
            PrepareTimedOut = true;
            return true;
        }

        if (_battleTimer is not null && GetBattleElapsedMs(pausedMs) >= BattleTimeoutMs)
        {
            BattleTimedOut = true;
            return true;
        }

        return false;
    }
}

internal sealed class WorkflowContext(
    Logger logger,
    AppConfig config,
    AppState state,
    AdbDevice device,
    Vision vision,
    bool builderBase,
    bool runOnce,
    Action? onCycleReturnedHome = null
)
{
    private const int ZoomTimeoutMs = 60_000;
    private const int ZoomOutLoopDelayMs = 50;
    private const int ZoomBetweenSimpleGesturesMs = 100;
    private const int ZoomGestureSettleMs = 500;

    private string? _zoomScriptContent;
    private bool _warnedZoomUnavailable;

    public Logger Logger { get; } = logger ?? throw new ArgumentNullException(nameof(logger));
    public AppConfig Config { get; } = config ?? throw new ArgumentNullException(nameof(config));
    public AppState State { get; } = state ?? throw new ArgumentNullException(nameof(state));
    public AdbDevice Device { get; } = device ?? throw new ArgumentNullException(nameof(device));
    public Vision Vision { get; } = vision ?? throw new ArgumentNullException(nameof(vision));
    public bool BuilderBase { get; } = builderBase;
    public bool RunOnce { get; } = runOnce;
    public bool DeadBaseActive { get; } = IsModeEnabled(config, MatchMode.DeadBase);
    public bool LiveBaseActive { get; } = IsModeEnabled(config, MatchMode.LiveBase);

    public bool TargetBuilderBase { get; set; } = builderBase;
    public ImageFrame Frame { get; set; } = null!;
    public bool BattleEntered { get; set; }
    public long? LastDamage { get; set; }
    public bool SurrenderRequested { get; set; }
    public bool PendingReturnHomeConfirm { get; set; }
    public bool AwaitingMainScreenAfterEndBattle { get; set; }
    public bool ReturningHomeAfterRun { get; set; }
    public bool ReturningHomeComplete { get; set; }
    public bool SessionComplete { get; set; }
    public int CompletedCycles { get; private set; }

    internal static bool IsModeEnabled(AppConfig config, MatchMode mode) =>
        config.AttackTypeEnable is { } flags && (uint)mode < (uint)flags.Length && flags[(int)mode];

    public bool IsAborted(
        AttackPhase phase,
        CancellationToken cancellationToken,
        long pausedMs = 0
    ) => State.ShouldStop(cancellationToken) || phase.HasTimedOut(pausedMs);

    public async Task<ImageFrame?> ZoomOutAsync(CancellationToken cancellationToken = default)
    {
        if (State.ShouldStop(cancellationToken))
        {
            return null;
        }

        Logger.Info("Zooming out");

        for (var simple = 1; simple <= 2; simple++)
        {
            if (State.ShouldStop(cancellationToken))
            {
                return null;
            }

            var (performed, _, _, _, _) = await RunZoomGestureAsync(
                    verify: false,
                    previousFrame: null,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!performed)
            {
                Logger.Debug($"Aborted during initial gesture {simple}/2");
                return null;
            }

            if (simple < 2)
            {
                await Vision
                    .DelayAsync(ZoomBetweenSimpleGesturesMs, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        double lastMeanDiff = 0;
        ImageFrame? previousFrame = null;
        var zoomTimer = Stopwatch.StartNew();
        var verificationGestures = 0;
        while (zoomTimer.ElapsedMilliseconds < ZoomTimeoutMs)
        {
            if (State.ShouldStop(cancellationToken))
            {
                return null;
            }

            await Vision.DelayAsync(ZoomOutLoopDelayMs, cancellationToken).ConfigureAwait(false);

            // Reuse the prior iteration's post-gesture frame as the next baseline
            // so verification only captures once per gesture after the first round.
            var (performed, stable, meanDiff, samples, after) = await RunZoomGestureAsync(
                    verify: true,
                    previousFrame,
                    cancellationToken
                )
                .ConfigureAwait(false);
            previousFrame = after;
            lastMeanDiff = meanDiff;
            verificationGestures++;
            if (!performed)
            {
                Logger.Debug(
                    $"Aborted during verification gesture #{verificationGestures} elapsed={zoomTimer.Elapsed.TotalSeconds:0.0}s"
                );
                return null;
            }

            if (stable)
            {
                Logger.Debug(
                    $"Zoom-out settled gestures={verificationGestures} elapsed={zoomTimer.Elapsed.TotalSeconds:0.0}s meanDiff={meanDiff:0.00} threshold=2.00 samples={samples}"
                );
                return after;
            }
        }

        Logger.Warn(
            $"Zoom-out did not stabilize within {ZoomTimeoutMs / 1000}s gestures={verificationGestures} lastMeanDiff={lastMeanDiff:0.00} threshold=2.00; continuing"
        );
        return null;
    }

    private async Task<(
        bool Performed,
        bool Stable,
        double MeanDiff,
        int Samples,
        ImageFrame? After
    )> RunZoomGestureAsync(
        bool verify,
        ImageFrame? previousFrame,
        CancellationToken cancellationToken
    )
    {
        if (_zoomScriptContent is null)
        {
            var scriptPath = Vision.ResolveAssetFile(
                Path.Combine(AndroidConstants.MinitouchAssetsDirectory, "zoom.minitouch")
            );
            if (!File.Exists(scriptPath))
            {
                WarnZoomOnce($"Zoom script missing path='{scriptPath}'; skipping zoom-out");
                return (false, false, 0, 0, null);
            }

            var content = File.ReadAllText(scriptPath);
            if (string.IsNullOrWhiteSpace(content))
            {
                WarnZoomOnce($"Zoom script empty path='{scriptPath}'; skipping zoom-out");
                return (false, false, 0, 0, null);
            }

            _zoomScriptContent = content;
        }

        var before = verify
            ? (previousFrame ?? await Vision.CaptureAsync(cancellationToken).ConfigureAwait(false))
            : null;
        if (
            !await Device
                .TryRunMinitouchScriptAsync(_zoomScriptContent, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            WarnZoomOnce("Minitouch unavailable; skipping zoom-out");
            return (false, false, 0, 0, null);
        }

        _warnedZoomUnavailable = false;
        await Vision.DelayAsync(ZoomGestureSettleMs, cancellationToken).ConfigureAwait(false);

        if (before is null)
        {
            return (true, false, 0, 0, null);
        }

        var after = await Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var (nearlyEqual, meanDiff, samples) = FrameDiff(before, after);
        if (double.IsNaN(meanDiff))
        {
            Logger.Warn(
                $"Frame size changed during zoom-out before={before.Width}x{before.Height} after={after.Width}x{after.Height}"
            );
        }
        return (true, nearlyEqual, meanDiff, samples, after);
    }

    private void WarnZoomOnce(string message)
    {
        if (_warnedZoomUnavailable)
        {
            return;
        }

        _warnedZoomUnavailable = true;
        Logger.Warn(message);
    }

    private static (bool NearlyEqual, double MeanChannelDiff, int Samples) FrameDiff(
        ImageFrame before,
        ImageFrame after
    )
    {
        if (before.Width != after.Width || before.Height != after.Height)
        {
            return (false, double.NaN, 0);
        }

        var byteCount = before.Width * before.Height * 4;
        var stride = Math.Max(4, byteCount / 4 / 2000 * 4);
        ReadOnlySpan<byte> beforeRgba = before.Rgba;
        ReadOnlySpan<byte> afterRgba = after.Rgba;
        long difference = 0;
        var samples = 0;
        for (var i = 0; i + 2 < byteCount; i += stride)
        {
            difference += Math.Abs(beforeRgba[i] - afterRgba[i]);
            difference += Math.Abs(beforeRgba[i + 1] - afterRgba[i + 1]);
            difference += Math.Abs(beforeRgba[i + 2] - afterRgba[i + 2]);
            samples++;
        }

        if (samples == 0)
        {
            return (false, 0, 0);
        }

        var meanDiff = difference / (double)(samples * 3);
        return (difference <= (long)samples * 3 * 2, meanDiff, samples);
    }

    public void CompleteCycle(bool returnedHome)
    {
        CompletedCycles++;
        if (returnedHome)
        {
            onCycleReturnedHome?.Invoke();
        }

        Logger.Debug(
            $"Cycle finished index={CompletedCycles} returnedHome={returnedHome} restartPending={State.Restart}"
        );

        if (RunOnce && !State.Restart)
        {
            Logger.Info("Completed single cycle (--once)");
            SessionComplete = true;
        }
    }

    public async Task RestartGameAsync(string reason, CancellationToken cancellationToken)
    {
        Logger.Warn($"Restarting game: {reason}");
        Logger.Info("Restarting the game");
        await Device.StopGameAsync(cancellationToken).ConfigureAwait(false);
        await Vision.DelayAsync(1000, cancellationToken).ConfigureAwait(false);
        await Device.LaunchGameAsync(cancellationToken).ConfigureAwait(false);
        await Vision.DelayAsync(1000, cancellationToken).ConfigureAwait(false);
        State.Restart = true;
    }

    public async Task RebootAndroidAsync(CancellationToken cancellationToken)
    {
        Logger.Info("Rebooting Android");
        await Device.ShellAsync("reboot", cancellationToken).ConfigureAwait(false);
        await Vision.DelayAsync(1000, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RestartIfTimedOutAsync(
        AttackPhase phase,
        string label,
        CancellationToken cancellationToken,
        long pausedMs = 0
    )
    {
        ArgumentNullException.ThrowIfNull(phase);
        if (!phase.HasTimedOut(pausedMs))
        {
            return false;
        }

        var reason = phase.PrepareTimedOut
            ? $"{label} prepare phase timed out limit={phase.PrepareTimeoutMs / 1000}s"
            : $"{label} battle phase timed out limit={phase.BattleTimeoutMs / 1000}s";
        await RestartGameAsync(reason, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class WorkflowEngine(
    int modalResetTimeoutMs = WorkflowEngine.DefaultModalResetTimeoutMs,
    int modalRestartTimeoutMs = WorkflowEngine.DefaultModalRestartTimeoutMs
)
{
    public const int PollMs = 250;

    private const int DefaultModalResetTimeoutMs = 10_000;
    private const int DefaultModalRestartTimeoutMs = 30_000;
    private const int GameAliveCheckIntervalMs = 3000;
    private const int GameDeadConfirmTimeoutMs = 3_000;
    private const int UnmatchedTimeoutMs = 120_000;
    private const int UnmatchedStatusLogIntervalMs = 10_000;
    private const int MainScreenWaitTimeoutMs = 105_000;
    private const int MainScreenRecoveryTimeoutMs = 180_000;

    private readonly List<ScreenRule> _rules = [];
    private readonly List<Action> _cycleResets = [];
    private readonly List<Action> _restartResets = [];
    private readonly int _modalResetTimeoutMs = modalResetTimeoutMs;
    private readonly int _modalRestartTimeoutMs = modalRestartTimeoutMs;
    private bool _sorted = true;

    private Stopwatch? _modalTimer;
    private Stopwatch? _modalEscalationTimer;
    private Stopwatch? _unmatchedTimer;
    private Stopwatch? _lastAliveCheck;
    private long _lastUnmatchedLogMs;
    private Stopwatch? _gameDeadTimer;
    private Stopwatch? _mainScreenWaitTimer;
    private Stopwatch? _mainScreenRecoveryTimer;
    private bool _loggedWaiting;

    public void Register(ScreenRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _rules.Add(rule);
        _sorted = false;
    }

    public void RegisterCycleReset(Action reset)
    {
        ArgumentNullException.ThrowIfNull(reset);
        _cycleResets.Add(reset);
    }

    public void RegisterRestartReset(Action reset)
    {
        ArgumentNullException.ThrowIfNull(reset);
        _restartResets.Add(reset);
    }

    public void ResetCycleState()
    {
        foreach (var reset in _cycleResets)
        {
            reset();
        }
    }

    public void ResetAllForRestart(WorkflowContext ctx) =>
        ResetAllForRestart(ctx, resetEscalation: true);

    private void ResetAllForRestart(WorkflowContext ctx, bool resetEscalation)
    {
        ResetCycleState();
        foreach (var reset in _restartResets)
        {
            reset();
        }

        ctx.BattleEntered = false;
        ctx.SurrenderRequested = false;
        ctx.PendingReturnHomeConfirm = false;
        ctx.AwaitingMainScreenAfterEndBattle = false;
        if (resetEscalation)
        {
            ResetWatchdog();
        }
        else
        {
            ResetModalTimers(resetEscalation: false);
            ResetUnmatchedTimers();
        }
    }

    public void ResetWatchdog()
    {
        ResetModalTimers(resetEscalation: true);
        _mainScreenRecoveryTimer = null;
        ResetUnmatchedTimers();
    }

    internal ScreenRule? MatchRule(WorkflowContext ctx)
    {
        EnsureSorted();
        foreach (var rule in _rules)
        {
            if (rule.Matches(ctx))
            {
                return rule;
            }
        }

        return null;
    }

    public async Task<(ScreenRule? Matched, int DelayMs)> StepAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ctx.Frame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        if (ctx.State.ShouldStop(cancellationToken))
        {
            return (null, 0);
        }

        var matched = MatchRule(ctx);
        if (matched is null)
        {
            return (null, PollMs);
        }

        var delayMs = await matched.HandleAsync(ctx, cancellationToken).ConfigureAwait(false);
        return (matched, delayMs);
    }

    public async Task RunLoopAsync(
        WorkflowContext ctx,
        Func<bool> isDone,
        Action<ScreenRule?> onStepCompleted,
        CancellationToken cancellationToken
    )
    {
        while (ctx.State.RunState && !cancellationToken.IsCancellationRequested && !isDone())
        {
            if (ctx.State.Restart)
            {
                ctx.Logger.Info("Restart requested; resetting workflow state");
                ctx.State.Restart = false;
                ResetAllForRestart(ctx);
                continue;
            }

            var (matched, delayMs) = await StepAsync(ctx, cancellationToken).ConfigureAwait(false);
            onStepCompleted(matched);

            if (ctx.State.Restart)
            {
                continue;
            }

            if (ctx.State.ShouldStop(cancellationToken) || isDone())
            {
                return;
            }

            if (matched is null)
            {
                delayMs = await HandleUnmatchedAsync(ctx, cancellationToken).ConfigureAwait(false);
            }
            else if (matched.Priority == WorkflowPriority.Modal)
            {
                ResetUnmatchedTimers();
                _modalTimer ??= Stopwatch.StartNew();
                _modalEscalationTimer ??= Stopwatch.StartNew();
                if (_modalEscalationTimer.ElapsedMilliseconds >= _modalRestartTimeoutMs)
                {
                    ResetModalTimers(resetEscalation: true);
                    await ctx.RestartGameAsync(
                            $"Obstacles unresolved for {_modalRestartTimeoutMs / 1000}s",
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    continue;
                }

                if (_modalTimer.ElapsedMilliseconds >= _modalResetTimeoutMs)
                {
                    ctx.Logger.Warn(
                        $"Obstacles unresolved for {_modalResetTimeoutMs / 1000}s (total {_modalEscalationTimer.Elapsed.TotalSeconds:0.0}s/{_modalRestartTimeoutMs / 1000}s); resetting workflow state"
                    );
                    ResetAllForRestart(ctx, resetEscalation: false);
                    continue;
                }
            }
            else if (matched.Priority != WorkflowPriority.Chest)
            {
                ResetModalTimers(resetEscalation: true);
                ResetUnmatchedTimers();
            }

            if (delayMs > 0)
            {
                await Vision.DelayAsync(delayMs, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void ResetModalTimers(bool resetEscalation)
    {
        _modalTimer = null;
        if (resetEscalation)
        {
            _modalEscalationTimer = null;
        }
    }

    private void ResetUnmatchedTimers()
    {
        _unmatchedTimer = null;
        _lastAliveCheck = null;
        _lastUnmatchedLogMs = 0;
        _gameDeadTimer = null;
        _mainScreenWaitTimer = null;
        _loggedWaiting = false;
    }

    private async Task<bool> ConfirmGameDeadAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        if (await ctx.Device.IsGameRunningAsync(cancellationToken).ConfigureAwait(false))
        {
            _gameDeadTimer = null;
            return false;
        }

        if (_gameDeadTimer is null)
        {
            _gameDeadTimer = Stopwatch.StartNew();
            return false;
        }

        if (_gameDeadTimer.ElapsedMilliseconds < GameDeadConfirmTimeoutMs)
        {
            return false;
        }

        _gameDeadTimer = null;
        return true;
    }

    private async Task<int> HandleUnmatchedAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ResetModalTimers(resetEscalation: true);

        if (ctx.AwaitingMainScreenAfterEndBattle)
        {
            if (!_loggedWaiting)
            {
                _loggedWaiting = true;
                ctx.Logger.Info("Waiting for main village screen");
            }

            _mainScreenWaitTimer ??= Stopwatch.StartNew();

            if (await ConfirmGameDeadAsync(ctx, cancellationToken).ConfigureAwait(false))
            {
                _mainScreenRecoveryTimer ??= Stopwatch.StartNew();
                if (_mainScreenRecoveryTimer.ElapsedMilliseconds >= MainScreenRecoveryTimeoutMs)
                {
                    ctx.Logger.Warn(
                        $"Game stayed dead for {_mainScreenRecoveryTimer.Elapsed.TotalSeconds:0.0}s (limit={MainScreenRecoveryTimeoutMs / 1000}s) during startup; rebooting Android"
                    );
                    _mainScreenRecoveryTimer = null;
                    await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
                    ctx.State.Restart = true;
                    return 0;
                }

                await ctx.RestartGameAsync(
                        $"Game not running while waiting for main screen elapsed={_mainScreenRecoveryTimer.Elapsed.TotalSeconds:0.0}s/{MainScreenRecoveryTimeoutMs / 1000}s",
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                _mainScreenWaitTimer = null;
                ctx.State.Restart = false;
                return 1000;
            }

            if (_mainScreenWaitTimer.ElapsedMilliseconds >= MainScreenWaitTimeoutMs)
            {
                ctx.Logger.Warn(
                    $"Timed out waiting for main screen elapsed={_mainScreenWaitTimer.Elapsed.TotalSeconds:0.0}s limit={MainScreenWaitTimeoutMs / 1000}s; rebooting Android"
                );
                _mainScreenRecoveryTimer = null;
                await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
                ctx.State.Restart = true;
                return 0;
            }

            return 1000;
        }

        _unmatchedTimer ??= Stopwatch.StartNew();
        _lastAliveCheck ??= Stopwatch.StartNew();

        if (!_loggedWaiting)
        {
            _loggedWaiting = true;
            ctx.Logger.Info("Waiting for recognized screen");
        }

        var elapsedMs = _unmatchedTimer.ElapsedMilliseconds;
        if (elapsedMs - _lastUnmatchedLogMs >= UnmatchedStatusLogIntervalMs)
        {
            _lastUnmatchedLogMs = elapsedMs;
            ctx.Logger.Debug(
                $"Still waiting for recognized screen elapsed={elapsedMs / 1000.0:0.0}s"
            );
        }

        if (_lastAliveCheck.ElapsedMilliseconds >= GameAliveCheckIntervalMs)
        {
            _lastAliveCheck.Restart();
            if (await ConfirmGameDeadAsync(ctx, cancellationToken).ConfigureAwait(false))
            {
                await ctx.RestartGameAsync(
                        $"Game process not running for {GameDeadConfirmTimeoutMs / 1000}s",
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                return 0;
            }
        }

        if (elapsedMs >= UnmatchedTimeoutMs)
        {
            await ctx.RestartGameAsync(
                    $"No screen matched within {UnmatchedTimeoutMs / 1000}s",
                    cancellationToken
                )
                .ConfigureAwait(false);
            return 0;
        }

        return PollMs;
    }

    private void EnsureSorted()
    {
        if (_sorted)
        {
            return;
        }

        var ordered = _rules.OrderBy(rule => rule.Priority).ToArray();
        _rules.Clear();
        _rules.AddRange(ordered);
        _sorted = true;
    }

    internal static async Task<(Stopwatch? Timer, int DelayMs)> HandleFindUnavailableAsync(
        WorkflowContext ctx,
        Stopwatch? timer,
        int timeoutMs,
        CancellationToken cancellationToken
    )
    {
        if (timer is null)
        {
            ctx.Logger.Info("Find button unavailable; waiting for cooldown");
            ctx.Logger.Debug($"timeoutMs={timeoutMs} pollMs={PollMs}");
            return (Stopwatch.StartNew(), PollMs);
        }

        if (timer.ElapsedMilliseconds >= timeoutMs)
        {
            await ctx.RestartGameAsync(
                    $"Find button stayed unavailable timeout={timeoutMs / 1000}s",
                    cancellationToken
                )
                .ConfigureAwait(false);
            return (null, 0);
        }

        return (timer, PollMs);
    }

    public static async Task<bool> TryActivateBattleSpeedAsync(
        WorkflowContext ctx,
        AttackPhase phase,
        ImageFrame frame,
        CancellationToken cancellationToken,
        bool requireBattleTimerStarted = false
    )
    {
        if (
            (!requireBattleTimerStarted || phase.IsBattleTimerStarted)
            && !phase.IsBattleSpeedActivated
            && await ctx
                .Vision.TryClickAsync(ScreenCatalog.BattleSpeedButton, frame, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            phase.IsBattleSpeedActivated = true;
            ctx.Logger.Info("Enabled battle speed");
            return true;
        }

        return false;
    }

    public static long GetPauseAdjustedElapsedMs(
        Stopwatch timer,
        long pausedBaselineMs,
        long currentPausedMs
    ) => Math.Max(0L, timer.ElapsedMilliseconds - (currentPausedMs - pausedBaselineMs));

    public static string FormatAttackBarSummary(
        IEnumerable<(string TroopKey, int Quantity, int Page)> slots
    )
    {
        ArgumentNullException.ThrowIfNull(slots);

        var summary = string.Join(
            ", ",
            slots
                .Where(slot => slot.Quantity > 0)
                .Select(slot =>
                    slot.Page == 0
                        ? $"{slot.Quantity}x {slot.TroopKey}"
                        : $"{slot.Quantity}x {slot.TroopKey} (p{slot.Page + 1})"
                )
        );
        return summary.Length == 0 ? "empty" : summary;
    }

    public static void LogAttackBarSummary(Logger logger, string summary, bool isInitialScan)
    {
        if (isInitialScan)
        {
            logger.Info($"Read attack bar: {summary}");
        }
        else
        {
            logger.Debug($"Refreshed attack bar: {summary}");
        }
    }
}
