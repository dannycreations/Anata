using System.Diagnostics;
using Anata.Android;
using Anata.Catalog;
using Anata.Config;
using Anata.Core;

namespace Anata.Workflow;

internal enum WorkflowPriority
{
    Early = 0,
    Fatal = 10,
    Network = 20,
    Modal = 30,
    Chest = 40,
    LiveReplay = 45,
    PopUp = 50,
    EndBattle = 60,
    Battle = 70,
    Navigation = 80,
    Village = 90,
    Waiting = 100,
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
    Action? onCycleReturnedHome = null,
    Action<VillageResources>? onVillageResourcesUpdated = null,
    Action<MatchMode?, EndBattleResult>? onAttackLogged = null,
    Action? onBaseSkipped = null
)
{
    private readonly record struct FrameDiffResult(
        double MeanDiff,
        int EdgeMedianDiff,
        int EdgeSamples,
        int Samples
    );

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
    public MatchMode? MatchedBaseMode { get; set; }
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
        const double DiffThreshold = 2.0;
        const int EdgeStableThreshold = 2;
        const int MinEdgeSamples = 50;
        const int StableStreakRequired = 2;
        const int FirstIdleCheckGesture = 3;
        const int IdleRecheckInterval = 3;
        const double AnimationRatioTolerance = 1.35;

        for (var simple = 1; simple <= 2; simple++)
        {
            if (State.ShouldStop(cancellationToken))
            {
                return null;
            }

            var (performed, _, _) = await RunZoomGestureAsync(
                    verify: false,
                    previousFrame: null,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!performed)
            {
                Logger.Debug($"Zoom-out aborted during initial gesture {simple}/2");
                return null;
            }

            if (simple < 2)
            {
                await Vision
                    .DelayAsync(AppConstants.DelayMs, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        double lastMeanDiff = 0;
        ImageFrame? previousFrame = null;
        var zoomTimer = Stopwatch.StartNew();
        var verificationGestures = 0;
        var stableEdgeStreak = 0;
        var idleMatchedStreak = 0;
        double? lastIdleMean = null;
        var nextIdleCheckGesture = FirstIdleCheckGesture;
        var timeoutMs = AppConstants.Timeout2Ms;

        while (zoomTimer.ElapsedMilliseconds < timeoutMs)
        {
            if (State.ShouldStop(cancellationToken))
            {
                return null;
            }

            // Reuse the prior iteration's post-gesture frame as the next baseline
            // so verification only captures once per gesture after the first round.
            var (performed, diff, after) = await RunZoomGestureAsync(
                    verify: true,
                    previousFrame,
                    cancellationToken
                )
                .ConfigureAwait(false);
            previousFrame = after;
            lastMeanDiff = diff.MeanDiff;
            verificationGestures++;
            if (!performed)
            {
                Logger.Debug(
                    $"Zoom-out aborted during verification gesture={verificationGestures} elapsed={zoomTimer.Elapsed.TotalSeconds:0.0}s"
                );
                return null;
            }

            if (double.IsNaN(diff.MeanDiff))
            {
                stableEdgeStreak = 0;
                idleMatchedStreak = 0;
                lastIdleMean = null;
                continue;
            }

            if (diff.Samples > 0 && diff.MeanDiff <= DiffThreshold)
            {
                Logger.Debug(
                    $"Zoom-out settled mode=meanDiff gestures={verificationGestures} elapsed={zoomTimer.Elapsed.TotalSeconds:0.0}s meanDiff={diff.MeanDiff:0.00} threshold={DiffThreshold:0.00} samples={diff.Samples}"
                );
                return after;
            }

            if (diff.EdgeSamples >= MinEdgeSamples && diff.EdgeMedianDiff <= EdgeStableThreshold)
            {
                stableEdgeStreak++;
                if (stableEdgeStreak >= StableStreakRequired)
                {
                    Logger.Debug(
                        $"Zoom-out settled mode=edgeStable gestures={verificationGestures} elapsed={zoomTimer.Elapsed.TotalSeconds:0.0}s meanDiff={diff.MeanDiff:0.00} edgeMedian={diff.EdgeMedianDiff} edgeSamples={diff.EdgeSamples} streak={stableEdgeStreak}"
                    );
                    return after;
                }
            }
            else
            {
                stableEdgeStreak = 0;
            }

            var shouldProbeIdle =
                verificationGestures >= nextIdleCheckGesture
                || (
                    lastIdleMean is { } knownIdle
                    && diff.MeanDiff <= knownIdle * AnimationRatioTolerance + DiffThreshold
                );
            if (
                shouldProbeIdle
                && after is not null
                && zoomTimer.ElapsedMilliseconds < timeoutMs
                && !State.ShouldStop(cancellationToken)
            )
            {
                await Vision
                    .DelayAsync(AppConstants.Delay2Ms, cancellationToken)
                    .ConfigureAwait(false);
                if (State.ShouldStop(cancellationToken))
                {
                    return null;
                }

                var idleFrame = await Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
                var idleDiff = FrameDiff(after, idleFrame);
                previousFrame = idleFrame;

                if (double.IsNaN(idleDiff.MeanDiff))
                {
                    Logger.Warn("Frame size changed during zoom-out idle check");
                    Logger.Debug(
                        $"before={after.Width}x{after.Height} after={idleFrame.Width}x{idleFrame.Height}"
                    );
                    idleMatchedStreak = 0;
                    lastIdleMean = null;
                    nextIdleCheckGesture = verificationGestures + IdleRecheckInterval;
                    continue;
                }

                if (idleDiff.MeanDiff > DiffThreshold)
                {
                    lastIdleMean = idleDiff.MeanDiff;
                    var meanMatchesIdle =
                        diff.MeanDiff
                        <= idleDiff.MeanDiff * AnimationRatioTolerance + DiffThreshold;
                    var edgeMatchesIdle =
                        diff.EdgeSamples < MinEdgeSamples
                        || diff.EdgeMedianDiff
                            <= idleDiff.EdgeMedianDiff * AnimationRatioTolerance
                                + EdgeStableThreshold;
                    if (meanMatchesIdle && edgeMatchesIdle)
                    {
                        idleMatchedStreak++;
                        if (idleMatchedStreak >= StableStreakRequired)
                        {
                            Logger.Debug(
                                $"Zoom-out settled mode=animationAdjusted gestures={verificationGestures} elapsed={zoomTimer.Elapsed.TotalSeconds:0.0}s meanDiff={diff.MeanDiff:0.00} idleMean={idleDiff.MeanDiff:0.00} edgeMedian={diff.EdgeMedianDiff} idleEdgeMedian={idleDiff.EdgeMedianDiff} streak={idleMatchedStreak}"
                            );
                            return idleFrame;
                        }

                        nextIdleCheckGesture = verificationGestures + 1;
                        continue;
                    }
                }
                else
                {
                    lastIdleMean = null;
                }

                idleMatchedStreak = 0;
                nextIdleCheckGesture = verificationGestures + IdleRecheckInterval;
            }
        }

        Logger.Warn("Zoom-out did not stabilize in time; continuing");
        Logger.Debug(
            $"limit={timeoutMs / 1000}s gestures={verificationGestures} lastMeanDiff={lastMeanDiff:0.00} threshold={DiffThreshold:0.00}"
        );
        return null;
    }

    private async Task<(
        bool Performed,
        FrameDiffResult Diff,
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
                Path.Combine(AppConstants.MinitouchAssetsDirectory, "zoom.minitouch")
            );
            if (!File.Exists(scriptPath))
            {
                WarnZoomOnce("Zoom script missing; skipping zoom-out", $"path='{scriptPath}'");
                return (false, default, null);
            }

            string content;
            try
            {
                content = File.ReadAllText(scriptPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                WarnZoomOnce(
                    "Could not read zoom script; skipping zoom-out",
                    $"path='{scriptPath}' err='{ex.GetType().Name}: {ex.Message}'"
                );
                return (false, default, null);
            }

            if (string.IsNullOrWhiteSpace(content))
            {
                WarnZoomOnce("Zoom script is empty; skipping zoom-out", $"path='{scriptPath}'");
                return (false, default, null);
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
            return (false, default, null);
        }

        _warnedZoomUnavailable = false;
        await Vision.DelayAsync(AppConstants.Delay2Ms, cancellationToken).ConfigureAwait(false);

        if (before is null)
        {
            return (true, default, null);
        }

        var after = await Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var diff = FrameDiff(before, after);
        if (double.IsNaN(diff.MeanDiff))
        {
            Logger.Warn("Frame size changed during zoom-out");
            Logger.Debug(
                $"before={before.Width}x{before.Height} after={after.Width}x{after.Height}"
            );
        }
        return (true, diff, after);
    }

    private void WarnZoomOnce(string message, string? detail = null)
    {
        if (_warnedZoomUnavailable)
        {
            return;
        }

        _warnedZoomUnavailable = true;
        Logger.Warn(message);
        if (detail is not null)
        {
            Logger.Debug(detail);
        }
    }

    private static FrameDiffResult FrameDiff(ImageFrame before, ImageFrame after)
    {
        if (before.Width != after.Width || before.Height != after.Height)
        {
            return new FrameDiffResult(double.NaN, 0, 0, 0);
        }

        const int EdgeNeighborOffset = 4;
        const int EdgeContrastThreshold = 3 * 12;

        var width = before.Width;
        var height = before.Height;
        // Sample the interior playfield to exclude HUD elements and outer animated scenery borders.
        var left = width < 32 ? 0 : width * 12 / 100;
        var right = width < 32 ? width : width * 88 / 100;
        var top = height < 32 ? 0 : height * 21 / 100;
        var bottom = height < 32 ? height : height * 74 / 100;
        var totalPixels = (long)(right - left) * (bottom - top);
        if (totalPixels <= 0)
        {
            return default;
        }

        var step = Math.Max(1, (int)Math.Sqrt(totalPixels / 2000.0));
        ReadOnlySpan<byte> beforeRgba = before.Rgba;
        ReadOnlySpan<byte> afterRgba = after.Rgba;
        Span<int> edgeHistogram = stackalloc int[256];
        long difference = 0;
        var samples = 0;
        var edgeSamples = 0;

        for (var y = top; y < bottom; y += step)
        {
            var rowOffset = y * width * 4;
            var checkDown = y + EdgeNeighborOffset < height;
            for (var x = left; x < right; x += step)
            {
                var index = rowOffset + x * 4;
                var pixelDiffSum =
                    Math.Abs(beforeRgba[index] - afterRgba[index])
                    + Math.Abs(beforeRgba[index + 1] - afterRgba[index + 1])
                    + Math.Abs(beforeRgba[index + 2] - afterRgba[index + 2]);
                difference += pixelDiffSum;
                samples++;

                var isEdge = false;
                if (x + EdgeNeighborOffset < width)
                {
                    var rightIdx = index + EdgeNeighborOffset * 4;
                    var contrast =
                        Math.Abs(beforeRgba[index] - beforeRgba[rightIdx])
                        + Math.Abs(beforeRgba[index + 1] - beforeRgba[rightIdx + 1])
                        + Math.Abs(beforeRgba[index + 2] - beforeRgba[rightIdx + 2]);
                    isEdge = contrast >= EdgeContrastThreshold;
                }
                if (!isEdge && checkDown)
                {
                    var downIdx = index + EdgeNeighborOffset * width * 4;
                    var contrast =
                        Math.Abs(beforeRgba[index] - beforeRgba[downIdx])
                        + Math.Abs(beforeRgba[index + 1] - beforeRgba[downIdx + 1])
                        + Math.Abs(beforeRgba[index + 2] - beforeRgba[downIdx + 2]);
                    isEdge = contrast >= EdgeContrastThreshold;
                }

                if (isEdge)
                {
                    edgeHistogram[pixelDiffSum / 3]++;
                    edgeSamples++;
                }
            }
        }

        if (samples == 0)
        {
            return default;
        }

        var edgeMedian = 0;
        if (edgeSamples > 0)
        {
            var target = (edgeSamples + 1) / 2;
            var cumulative = 0;
            for (var bin = 0; bin < edgeHistogram.Length; bin++)
            {
                cumulative += edgeHistogram[bin];
                if (cumulative >= target)
                {
                    edgeMedian = bin;
                    break;
                }
            }
        }

        return new FrameDiffResult(
            difference / (double)(samples * 3),
            edgeMedian,
            edgeSamples,
            samples
        );
    }

    public void UpdateVillageResources(VillageResources resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        Logger.Info(
            $"Village resources: G={VillageResources.FormatAmount(resources.Gold)} "
                + $"E={VillageResources.FormatAmount(resources.Elixir)} "
                + $"DE={VillageResources.FormatAmount(resources.DarkElixir)} "
                + $"Gems={VillageResources.FormatAmount(resources.Gems)} "
                + $"Builders={VillageResources.FormatBuilders(resources.Builders)}"
        );
        onVillageResourcesUpdated?.Invoke(resources);
    }

    public void RecordAttack(EndBattleResult report)
    {
        ArgumentNullException.ThrowIfNull(report);
        onAttackLogged?.Invoke(MatchedBaseMode, report);
    }

    public void RecordSkippedBase() => onBaseSkipped?.Invoke();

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
        Logger.Warn(reason);
        Logger.Info("Restarting the game");
        await Device.StopGameAsync(cancellationToken).ConfigureAwait(false);
        await Vision.DelayAsync(AppConstants.Delay3Ms, cancellationToken).ConfigureAwait(false);
        await Device.LaunchGameAsync(cancellationToken).ConfigureAwait(false);
        await Vision.DelayAsync(AppConstants.Delay3Ms, cancellationToken).ConfigureAwait(false);
        State.Restart = true;
    }

    public async Task RebootAndroidAsync(CancellationToken cancellationToken)
    {
        Logger.Info("Rebooting Android");
        await Device.ShellAsync("reboot", cancellationToken).ConfigureAwait(false);
        await Vision.DelayAsync(AppConstants.Delay3Ms, cancellationToken).ConfigureAwait(false);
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

        var (reason, limitMs) = phase.PrepareTimedOut
            ? ($"{label} prepare phase timed out", phase.PrepareTimeoutMs)
            : ($"{label} battle phase timed out", phase.BattleTimeoutMs);
        Logger.Debug($"limit={limitMs / 1000}s pausedMs={pausedMs}");
        await RestartGameAsync(reason, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class WorkflowEngine(
    int modalResetTimeoutMs = AppConstants.TimeoutMs,
    int modalRestartTimeoutMs = AppConstants.Timeout3Ms
)
{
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
        ctx.MatchedBaseMode = null;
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
            return (null, AppConstants.DelayMs);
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
                ctx.Logger.Info("Resetting workflow state for restart");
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
            else if (matched.Priority is WorkflowPriority.Early or WorkflowPriority.Modal)
            {
                ResetUnmatchedTimers();
                _modalTimer ??= Stopwatch.StartNew();
                _modalEscalationTimer ??= Stopwatch.StartNew();
                if (_modalEscalationTimer.ElapsedMilliseconds >= _modalRestartTimeoutMs)
                {
                    ctx.Logger.Debug(
                        $"modalEscalation elapsed={_modalEscalationTimer.Elapsed.TotalSeconds:0.0}s limit={_modalRestartTimeoutMs / 1000}s"
                    );
                    ResetModalTimers(resetEscalation: true);
                    await ctx.RestartGameAsync(
                            "Obstacles remained unresolved past restart limit",
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    continue;
                }

                if (_modalTimer.ElapsedMilliseconds >= _modalResetTimeoutMs)
                {
                    ctx.Logger.Warn("Obstacles remained unresolved; resetting workflow state");
                    ctx.Logger.Debug(
                        $"elapsed={_modalEscalationTimer.Elapsed.TotalSeconds:0.0}s/{_modalRestartTimeoutMs / 1000}s resetLimit={_modalResetTimeoutMs / 1000}s"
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

        if (_gameDeadTimer.ElapsedMilliseconds < AppConstants.TimeoutMs)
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
                if (_mainScreenRecoveryTimer.ElapsedMilliseconds >= AppConstants.Timeout5Ms)
                {
                    ctx.Logger.Warn("Game remained stopped during main screen wait");
                    ctx.Logger.Debug(
                        $"elapsed={_mainScreenRecoveryTimer.Elapsed.TotalSeconds:0.0}s limit={AppConstants.Timeout5Ms / 1000}s"
                    );
                    _mainScreenRecoveryTimer = null;
                    await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
                    ctx.State.Restart = true;
                    return 0;
                }

                ctx.Logger.Debug(
                    $"elapsed={_mainScreenRecoveryTimer.Elapsed.TotalSeconds:0.0}s/{AppConstants.Timeout5Ms / 1000}s"
                );
                await ctx.RestartGameAsync(
                        "Game is not running while waiting for main screen",
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                _mainScreenWaitTimer = null;
                ctx.State.Restart = false;
                return AppConstants.Delay3Ms;
            }

            if (_mainScreenWaitTimer.ElapsedMilliseconds >= AppConstants.Timeout5Ms)
            {
                ctx.Logger.Warn("Timed out waiting for main village screen");
                ctx.Logger.Debug(
                    $"elapsed={_mainScreenWaitTimer.Elapsed.TotalSeconds:0.0}s limit={AppConstants.Timeout5Ms / 1000}s"
                );
                _mainScreenRecoveryTimer = null;
                await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
                ctx.State.Restart = true;
                return 0;
            }

            return AppConstants.Delay3Ms;
        }

        _unmatchedTimer ??= Stopwatch.StartNew();
        _lastAliveCheck ??= Stopwatch.StartNew();

        var elapsedMs = _unmatchedTimer.ElapsedMilliseconds;
        if (elapsedMs - _lastUnmatchedLogMs >= AppConstants.TimeoutMs)
        {
            _lastUnmatchedLogMs = elapsedMs;
            ctx.Logger.Debug(
                $"Still waiting for recognized screen elapsed={elapsedMs / 1000.0:0.0}s"
            );
        }

        if (_lastAliveCheck.ElapsedMilliseconds >= AppConstants.Delay3Ms)
        {
            _lastAliveCheck.Restart();
            if (await ConfirmGameDeadAsync(ctx, cancellationToken).ConfigureAwait(false))
            {
                ctx.Logger.Debug($"deadTimeout={AppConstants.TimeoutMs / 1000}s");
                await ctx.RestartGameAsync("Game process stopped unexpectedly", cancellationToken)
                    .ConfigureAwait(false);
                return 0;
            }
        }

        if (elapsedMs >= AppConstants.Timeout5Ms)
        {
            ctx.Logger.Debug(
                $"elapsed={elapsedMs / 1000.0:0.0}s limit={AppConstants.Timeout5Ms / 1000}s"
            );
            await ctx.RestartGameAsync("No recognized screen matched in time", cancellationToken)
                .ConfigureAwait(false);
            return 0;
        }

        return AppConstants.DelayMs;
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

    internal static Task<(Stopwatch? Timer, int DelayMs)> HandleFindUnavailableAsync(
        WorkflowContext ctx,
        Stopwatch? timer,
        int timeoutMs,
        CancellationToken cancellationToken
    ) =>
        HandleWaitTimeoutAsync(
            ctx,
            timer,
            timeoutMs,
            "Find button unavailable; waiting for cooldown",
            "Find button stayed unavailable past timeout",
            cancellationToken
        );

    internal static async Task<(Stopwatch? Timer, int DelayMs)> HandleWaitTimeoutAsync(
        WorkflowContext ctx,
        Stopwatch? timer,
        int timeoutMs,
        string waitMessage,
        string timeoutMessage,
        CancellationToken cancellationToken
    )
    {
        if (timer is null)
        {
            ctx.Logger.Info(waitMessage);
            ctx.Logger.Debug($"timeoutMs={timeoutMs} pollMs={AppConstants.DelayMs}");
            return (Stopwatch.StartNew(), AppConstants.DelayMs);
        }

        if (timer.ElapsedMilliseconds >= timeoutMs)
        {
            ctx.Logger.Debug(
                $"elapsed={timer.Elapsed.TotalSeconds:0.0}s limit={timeoutMs / 1000}s"
            );
            await ctx.RestartGameAsync(timeoutMessage, cancellationToken).ConfigureAwait(false);
            return (null, 0);
        }

        return (timer, AppConstants.DelayMs);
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
