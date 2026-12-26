using System.Diagnostics;
using System.Drawing;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal enum BoatWaitResult
{
    Ready,
    Waiting,
    TimedOutRetry,
    Exhausted,
}

internal sealed class VillageHandler(ElixirCartHandler elixirCart)
{
    private const int SwitchAttempts = 4;
    private const int SwitchVerifyTimeoutMs = 6000;
    private const int SwitchSettleMs = 3000;
    private const int BoatTapDelayMs = 120;
    private const int MissingBattleButtonTimeoutMs = 120_000;

    private bool _initialZoomDone;
    private int _switchAttempts;
    private long? _boatWaitStartedAt;
    private Stopwatch? _missingBattleButtonTimer;

    internal int CurrentSwitchAttempts => _switchAttempts;

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new ScreenRule(
                "HomeVillageScreen",
                WorkflowPriority.Village,
                ctx =>
                    !Vision.MatchPixels(ctx.Frame, ScreenCatalog.EndBattleButton)
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.HomeVillageScreen),
                (ctx, ct) => HandleVillageAsync(ctx, engine, isBuilderBaseScreen: false, ct)
            )
        );
        engine.Register(
            new ScreenRule(
                "BuilderBaseScreen",
                WorkflowPriority.Village,
                ctx =>
                    !Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBEndBattleButton)
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BuilderBaseScreen),
                (ctx, ct) => HandleVillageAsync(ctx, engine, isBuilderBaseScreen: true, ct)
            )
        );
        engine.RegisterRestartReset(Reset);
    }

    public void Reset()
    {
        _initialZoomDone = false;
        ClearBoatWait();
        _missingBattleButtonTimer = null;
    }

    internal void MarkBoatTapped(long timestamp) => _boatWaitStartedAt = timestamp;

    internal void ClearBoatWait()
    {
        _boatWaitStartedAt = null;
        _switchAttempts = 0;
    }

    internal BoatWaitResult CheckBoatWait(long nowTicks)
    {
        if (_boatWaitStartedAt is not { } startedAt)
        {
            return BoatWaitResult.Ready;
        }

        if (Stopwatch.GetElapsedTime(startedAt, nowTicks).TotalMilliseconds < SwitchVerifyTimeoutMs)
        {
            return BoatWaitResult.Waiting;
        }

        _boatWaitStartedAt = null;
        return RecordSwitchFailure();
    }

    internal BoatWaitResult RecordSwitchFailure()
    {
        _switchAttempts++;
        if (_switchAttempts >= SwitchAttempts)
        {
            _switchAttempts = 0;
            return BoatWaitResult.Exhausted;
        }

        return BoatWaitResult.TimedOutRetry;
    }

    private async Task<int> HandleVillageAsync(
        WorkflowContext ctx,
        WorkflowEngine engine,
        bool isBuilderBaseScreen,
        CancellationToken cancellationToken
    )
    {
        var completeCycle = false;
        if (
            ctx.PendingReturnHomeConfirm
            || ctx.SurrenderRequested
            || ctx.AwaitingMainScreenAfterEndBattle
            || ctx.BattleEntered
        )
        {
            completeCycle = ctx.PendingReturnHomeConfirm || ctx.BattleEntered;
            ctx.PendingReturnHomeConfirm = false;
            ctx.BattleEntered = false;
            ctx.SurrenderRequested = false;
            ctx.AwaitingMainScreenAfterEndBattle = false;
            engine.ResetCycleState();
        }

        engine.ResetWatchdog();

        if (completeCycle)
        {
            ctx.CompleteCycle(returnedHome: true);
            if (ctx.SessionComplete)
            {
                return 0;
            }
        }

        if (isBuilderBaseScreen != ctx.TargetBuilderBase)
        {
            _missingBattleButtonTimer = null;
            return await SwitchVillageAsync(ctx, isBuilderBaseScreen, cancellationToken)
                .ConfigureAwait(false);
        }

        ClearBoatWait();

        if (ctx.ReturningHomeAfterRun)
        {
            ctx.Logger.Info("Returned to Home Village");
            ctx.ReturningHomeComplete = true;
            return 0;
        }

        if (!_initialZoomDone)
        {
            await ctx.ZoomOutAsync(cancellationToken).ConfigureAwait(false);
            _initialZoomDone = true;
            return 0;
        }

        if (
            ctx.BuilderBase
            && elixirCart.IsDue
            && await elixirCart.TryOpenOnVillageAsync(ctx, cancellationToken).ConfigureAwait(false)
        )
        {
            return 0;
        }

        if (
            await ctx
                .Vision.TryClickAsync(ScreenCatalog.BattleButton, ctx.Frame, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            _missingBattleButtonTimer = null;
            ctx.Logger.Info("Opened Battle menu");
            return WorkflowEngine.PollMs;
        }

        _missingBattleButtonTimer ??= Stopwatch.StartNew();
        if (_missingBattleButtonTimer.ElapsedMilliseconds >= MissingBattleButtonTimeoutMs)
        {
            _missingBattleButtonTimer = null;
            await ctx.RestartGameAsync(
                    "Battle button not found on village screen",
                    cancellationToken
                )
                .ConfigureAwait(false);
            return 0;
        }

        return WorkflowEngine.PollMs;
    }

    private async Task<int> SwitchVillageAsync(
        WorkflowContext ctx,
        bool isBuilderBaseScreen,
        CancellationToken cancellationToken
    )
    {
        var source = isBuilderBaseScreen ? "Builder Base" : "Home Village";
        var destination = isBuilderBaseScreen ? "Home Village" : "Builder Base";

        var waitResult = CheckBoatWait(Stopwatch.GetTimestamp());
        if (waitResult == BoatWaitResult.Waiting)
        {
            return WorkflowEngine.PollMs;
        }

        if (waitResult == BoatWaitResult.Exhausted)
        {
            ctx.Logger.Warn(
                $"Failed to switch from {source} to {destination} after {SwitchAttempts} attempts"
            );
            return 1000;
        }

        if (waitResult == BoatWaitResult.TimedOutRetry)
        {
            ctx.Logger.Warn(
                $"Did not detect {destination} after tapping boat attempt={_switchAttempts}/{SwitchAttempts} timeoutMs={SwitchVerifyTimeoutMs}; retrying"
            );
        }

        if (
            isBuilderBaseScreen
            && await TryExitCavernAsync(ctx, cancellationToken).ConfigureAwait(false)
        )
        {
            return 0;
        }

        ctx.Logger.Info($"Switching from {source} to {destination}");
        var frame = await ctx.ZoomOutAsync(cancellationToken).ConfigureAwait(false);
        if (ctx.State.ShouldStop(cancellationToken))
        {
            return 0;
        }

        frame ??= await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var boatSpec = isBuilderBaseScreen
            ? ScreenCatalog.BuilderBaseBoat
            : ScreenCatalog.HomeVillageBoat;
        if (
            ctx.Vision.TryMatch(boatSpec, frame, cancellationToken, out var boat) && boat is { } pos
        )
        {
            ctx.Logger.Debug($"Tapping boat pos=({pos.X},{pos.Y}) delayMs={BoatTapDelayMs}");
            await ctx
                .Device.TapAsync(pos.X, pos.Y, BoatTapDelayMs, cancellationToken)
                .ConfigureAwait(false);
            MarkBoatTapped(Stopwatch.GetTimestamp());
            return WorkflowEngine.PollMs;
        }

        if (RecordSwitchFailure() == BoatWaitResult.Exhausted)
        {
            ctx.Logger.Warn(
                $"Failed to switch from {source} to {destination} after {SwitchAttempts} attempts"
            );
            return 1000;
        }

        ctx.Logger.Warn(
            $"Boat template not found in {source} attempt={_switchAttempts}/{SwitchAttempts}; retrying"
        );
        return WorkflowEngine.PollMs;
    }

    private static async Task<bool> TryExitCavernAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        string tunnelKind;
        Point tunnel;
        Rectangle offset;
        if (
            ctx.Vision.TryMatch(
                ScreenCatalog.TunnelOO,
                ctx.Frame,
                cancellationToken,
                out var ooCenter
            ) && ooCenter is { } oo
        )
        {
            tunnelKind = "TunnelOO";
            tunnel = oo;
            offset = ScreenCatalog.BBTunnelOOTapOffset;
        }
        else if (
            ctx.Vision.TryMatch(
                ScreenCatalog.TunnelBB,
                ctx.Frame,
                cancellationToken,
                out var bbCenter
            ) && bbCenter is { } bb
        )
        {
            tunnelKind = "TunnelBB";
            tunnel = bb;
            offset = ScreenCatalog.BBTunnelBBTapOffset;
        }
        else
        {
            return false;
        }

        var targetX = tunnel.X + Random.Shared.Next(offset.X, offset.Right);
        var targetY = tunnel.Y + Random.Shared.Next(offset.Y, offset.Bottom);
        ctx.Logger.Info("Exiting Builder Base cavern to main area");
        ctx.Logger.Debug(
            $"tunnel={tunnelKind} match=({tunnel.X},{tunnel.Y}) tap=({targetX},{targetY}) offsetRect={offset.X},{offset.Y},{offset.Width}x{offset.Height} settleMs={SwitchSettleMs}"
        );
        await ctx
            .Device.TapAsync(targetX, targetY, BoatTapDelayMs, cancellationToken)
            .ConfigureAwait(false);
        await Vision.DelayAsync(SwitchSettleMs, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
