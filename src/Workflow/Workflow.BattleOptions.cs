using System.Diagnostics;
using System.Drawing;
using Anata.Android;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal enum BattleOptionsKind
{
    MidBattle,
    Final,
}

internal enum BattleOptionsOutcome
{
    None,
    MidBattle,
    Final,
    Unresolved,
}

internal readonly record struct BattleOptionsResult(
    BattleOptionsOutcome Outcome,
    ImageFrame? CleanPage0Frame
);

internal sealed class BattleOptionsState
{
    public long? LastCheckTimestamp { get; set; }
    public long PausedMs { get; set; }
    public int MidBattleHandledCount { get; set; }
    public int LastHandledAtRefresh { get; set; }
    public bool FinalOptionsHandled { get; set; }

    public void Reset()
    {
        LastCheckTimestamp = null;
        PausedMs = 0;
        MidBattleHandledCount = 0;
        LastHandledAtRefresh = 0;
        FinalOptionsHandled = false;
    }
}

internal sealed class BattleOptionsHandler(BattleOptionsState state)
{
    internal const int CheckThrottleMs = 1000;
    private const int CloseTimeoutMs = 10_000;
    private const int MaxHandleTimeoutMs = 60_000;
    private const int RetryDelayMs = 1000;
    private const int SettleDelayMs = 2000;

    private HomeVillageWorkflow? _homeVillage;

    public BattleOptionsState State { get; } = state;

    public void Attach(HomeVillageWorkflow homeVillage)
    {
        ArgumentNullException.ThrowIfNull(homeVillage);
        _homeVillage = homeVillage;
    }

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new ScreenRule(
                "BattleOptionsPopup",
                WorkflowPriority.BattleOptions,
                ctx =>
                    ctx.Config.BattleOptionsMonitoring
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BattleOptionsPopup),
                HandleScreenRuleAsync
            )
        );
        engine.Register(
            new ScreenRule(
                "BattleOptionsFinalPopup",
                WorkflowPriority.BattleOptions,
                MatchesFinalPopup,
                HandleScreenRuleAsync
            )
        );
        engine.RegisterCycleReset(State.Reset);
    }

    private bool MatchesFinalPopup(WorkflowContext ctx)
    {
        if (!ctx.Config.BattleOptionsMonitoring)
        {
            return false;
        }

        if (Vision.MatchPixels(ctx.Frame, ScreenCatalog.BattleOptionsFinalPopup))
        {
            return true;
        }

        // BattleOptionsPopup runs right before this rule, so reaching here means
        // neither Battle Options popup matched the freshly captured frame.
        State.LastCheckTimestamp = Stopwatch.GetTimestamp();
        return false;
    }

    private async Task<int> HandleScreenRuleAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        var result = await HandleCurrentFrameAsync(
                ctx,
                ctx.Frame,
                forceCheck: true,
                cancellationToken
            )
            .ConfigureAwait(false);
        return result.Outcome == BattleOptionsOutcome.Unresolved ? WorkflowEngine.PollMs : 0;
    }

    public static BattleOptionsKind? DetectPopup(ImageFrame frame) =>
        Vision.MatchPixels(frame, ScreenCatalog.BattleOptionsPopup) ? BattleOptionsKind.MidBattle
        : Vision.MatchPixels(frame, ScreenCatalog.BattleOptionsFinalPopup) ? BattleOptionsKind.Final
        : null;

    public async Task<BattleOptionsResult> HandleCurrentFrameAsync(
        WorkflowContext ctx,
        ImageFrame? candidateFrame,
        bool forceCheck,
        CancellationToken cancellationToken
    )
    {
        if (!ctx.Config.BattleOptionsMonitoring || cancellationToken.IsCancellationRequested)
        {
            return new BattleOptionsResult(BattleOptionsOutcome.None, null);
        }

        if (
            candidateFrame is null
            && !forceCheck
            && State.LastCheckTimestamp is { } lastCheck
            && Stopwatch.GetElapsedTime(lastCheck).TotalMilliseconds < CheckThrottleMs
        )
        {
            return new BattleOptionsResult(BattleOptionsOutcome.None, null);
        }

        var initialFrame = candidateFrame
            ?? await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        if (DetectPopup(initialFrame) is null)
        {
            State.LastCheckTimestamp = Stopwatch.GetTimestamp();
            return new BattleOptionsResult(BattleOptionsOutcome.None, null);
        }

        var handlingTimer = Stopwatch.StartNew();
        var originalSelectedTroopKey = _homeVillage?.SelectedTroopKey;
        var handledMidBattle = false;
        var handledFinal = false;
        var needsBarRefresh = false;
        var resolved = false;
        ImageFrame? lastCleanPage0Frame = null;

        while (handlingTimer.ElapsedMilliseconds < MaxHandleTimeoutMs)
        {
            await Vision.DelayAsync(SettleDelayMs, cancellationToken).ConfigureAwait(false);
            if (IsStoppedOrTimedOut(ctx, cancellationToken))
            {
                return new BattleOptionsResult(BattleOptionsOutcome.Unresolved, null);
            }

            var popupFrame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var confirmedKind = DetectPopup(popupFrame);

            if (confirmedKind is null)
            {
                if (!needsBarRefresh)
                {
                    ctx.Logger.Debug($"Popup cleared during {SettleDelayMs}ms settle window");
                    resolved = true;
                    break;
                }
            }
            else
            {
                var (closed, nextKind) = await ClosePopupAsync(
                        ctx,
                        popupFrame,
                        confirmedKind.Value,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (!closed)
                {
                    State.LastCheckTimestamp = Stopwatch.GetTimestamp();
                    return new BattleOptionsResult(BattleOptionsOutcome.Unresolved, null);
                }

                _homeVillage?.ClearAttackBarSelection();
                if (confirmedKind.Value == BattleOptionsKind.Final)
                {
                    handledFinal = true;
                    needsBarRefresh = false;
                    lastCleanPage0Frame = null;
                    State.FinalOptionsHandled = true;
                }
                else
                {
                    handledMidBattle = true;
                    needsBarRefresh = _homeVillage?.IsBattleActive ?? false;
                    State.MidBattleHandledCount++;
                }

                if (nextKind is not null)
                {
                    continue;
                }

                if (!needsBarRefresh)
                {
                    resolved = true;
                    break;
                }
            }

            if (needsBarRefresh && _homeVillage is { } homeVillage)
            {
                var (interruptedByPopup, cleanPage0Frame) = await homeVillage
                    .RefreshAttackBarAfterPopupAsync(
                        ctx,
                        originalSelectedTroopKey,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                lastCleanPage0Frame = cleanPage0Frame;

                if (interruptedByPopup)
                {
                    continue;
                }

                if (IsStoppedOrTimedOut(ctx, cancellationToken))
                {
                    return new BattleOptionsResult(BattleOptionsOutcome.Unresolved, null);
                }

                State.LastHandledAtRefresh = State.MidBattleHandledCount;
            }

            needsBarRefresh = false;
            resolved = true;
            break;
        }

        State.LastCheckTimestamp = Stopwatch.GetTimestamp();
        if (!resolved)
        {
            ctx.Logger.Error(
                $"Battle Options popup persisted for {handlingTimer.Elapsed.TotalSeconds:0.0}s (limit={MaxHandleTimeoutMs / 1000}s); aborting popup handling"
            );
            return new BattleOptionsResult(BattleOptionsOutcome.Unresolved, null);
        }

        if (!handledFinal && !handledMidBattle)
        {
            return new BattleOptionsResult(BattleOptionsOutcome.None, null);
        }

        State.PausedMs += handlingTimer.ElapsedMilliseconds;
        ctx.Logger.Debug(
            $"Handled Battle Options elapsedMs={handlingTimer.ElapsedMilliseconds} midBattle={handledMidBattle} final={handledFinal} pausedTotalMs={State.PausedMs}"
        );
        return handledFinal
            ? new BattleOptionsResult(BattleOptionsOutcome.Final, null)
            : new BattleOptionsResult(BattleOptionsOutcome.MidBattle, lastCleanPage0Frame);
    }

    private bool IsStoppedOrTimedOut(WorkflowContext ctx, CancellationToken cancellationToken) =>
        (_homeVillage?.IsPhaseTimedOut() ?? false) || ctx.State.ShouldStop(cancellationToken);

    private async Task<(bool Closed, BattleOptionsKind? NextKind)> ClosePopupAsync(
        WorkflowContext ctx,
        ImageFrame initialPopupFrame,
        BattleOptionsKind kind,
        CancellationToken cancellationToken
    )
    {
        var closeTimer = Stopwatch.StartNew();
        var current = initialPopupFrame;
        var loggedDetection = false;

        while (!IsStoppedOrTimedOut(ctx, cancellationToken))
        {
            var tile = SelectTile(current, kind, Random.Shared);
            var region = TileClickRegion(kind, tile);
            var clickX = Random.Shared.Next(region.X, region.Right);
            var clickY = Random.Shared.Next(region.Y, region.Bottom);
            if (!loggedDetection)
            {
                ctx.Logger.Info($"Dismissing {kind} Battle Options popup");
                loggedDetection = true;
            }
            ctx.Logger.Debug(
                $"tile={tile + 1} tap=({clickX},{clickY}) region={region.X},{region.Y},{region.Width}x{region.Height}"
            );

            await ctx
                .Device.TapAsync(
                    clickX,
                    clickY,
                    AndroidConstants.DefaultTapDelayMs,
                    cancellationToken
                )
                .ConfigureAwait(false);
            await Vision.DelayAsync(RetryDelayMs, cancellationToken).ConfigureAwait(false);

            current = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var currentKind = DetectPopup(current);
            if (currentKind is null)
            {
                return (true, null);
            }

            if (currentKind != kind)
            {
                return (true, currentKind);
            }

            if (closeTimer.ElapsedMilliseconds >= CloseTimeoutMs)
            {
                ctx.Logger.Error(
                    $"Battle Options popup ({kind}) did not close within {CloseTimeoutMs / 1000}s"
                );
                break;
            }
        }

        return (false, null);
    }

    internal static int SelectTile(ImageFrame frame, BattleOptionsKind kind, Random random)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(random);

        var spec =
            kind == BattleOptionsKind.MidBattle
                ? ScreenCatalog.BattleOptionsMidBattle
                : ScreenCatalog.BattleOptionsFinal;

        for (var tile = 0; tile < ScreenCatalog.BattleOptionTileCount; tile++)
        {
            var point = spec.ThumbPoints[tile];
            if (Vision.MatchesPixel(frame, point.X, point.Y, point.Rgb, point.Tolerance))
            {
                return tile;
            }
        }

        Span<int> available = stackalloc int[ScreenCatalog.BattleOptionTileCount];
        var availableCount = 0;
        for (var tile = 0; tile < ScreenCatalog.BattleOptionTileCount; tile++)
        {
            if (
                Vision.MatchesPixel(
                    frame,
                    ScreenCatalog.BattleOptionTileMarkerX[tile],
                    spec.FullRowY,
                    ScreenCatalog.BattleOptionFullRgb,
                    ScreenCatalog.BattleOptionColorTolerance
                )
            )
            {
                continue;
            }

            var point = spec.GoldPoints[tile];
            if (Vision.MatchesPixel(frame, point.X, point.Y, point.Rgb, point.Tolerance))
            {
                return tile;
            }

            available[availableCount++] = tile;
        }

        for (var tile = 0; tile < ScreenCatalog.BattleOptionTileCount; tile++)
        {
            var point = spec.WhitePoints[tile];
            if (Vision.MatchesPixel(frame, point.X, point.Y, point.Rgb, point.Tolerance))
            {
                return tile;
            }
        }

        return availableCount > 0
            ? available[random.Next(availableCount)]
            : random.Next(ScreenCatalog.BattleOptionTileCount);
    }

    internal static Rectangle TileClickRegion(BattleOptionsKind kind, int tile)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tile, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            tile,
            ScreenCatalog.BattleOptionTileCount
        );

        return (
            kind == BattleOptionsKind.MidBattle
                ? ScreenCatalog.BattleOptionsMidBattle
                : ScreenCatalog.BattleOptionsFinal
        ).TileRegions[tile];
    }
}
