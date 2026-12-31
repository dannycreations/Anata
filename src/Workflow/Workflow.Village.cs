using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed record VillageResources(
    long? Gold,
    long? Elixir,
    long? DarkElixir,
    long? Gems,
    (int Free, int Total)? Builders,
    bool HasDarkElixir
)
{
    public static VillageResources Read(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(frame);
        var gold = Reader.ReadNumber(frame, ScreenCatalog.VillageGold, cancellationToken);
        var elixir = Reader.ReadNumber(frame, ScreenCatalog.VillageElixir, cancellationToken);
        var hasDarkElixir = Vision.MatchPixels(frame, ScreenCatalog.VillageHasDarkElixir);
        var darkElixir = hasDarkElixir
            ? Reader.ReadNumber(frame, ScreenCatalog.VillageDarkElixir, cancellationToken)
            : null;
        var gemsRegion = hasDarkElixir
            ? ScreenCatalog.VillageGemsWithDarkElixir
            : ScreenCatalog.VillageGemsWithoutDarkElixir;
        var gems = Reader.ReadNumber(frame, gemsRegion, cancellationToken);
        var builders = ReadBuilders(frame, cancellationToken);
        return new VillageResources(gold, elixir, darkElixir, gems, builders, hasDarkElixir);
    }

    public static (int Free, int Total)? ReadBuilders(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    )
    {
        var text = Reader.Default.Read(
            frame,
            ScreenCatalog.VillageBuilder,
            cancellationToken: cancellationToken
        );
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var parts = text.Split('/');
        if (
            parts.Length != 2
            || !int.TryParse(
                parts[0].Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var free
            )
            || !int.TryParse(
                parts[1].Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var total
            )
            || total < 1
            || free > total
        )
        {
            return null;
        }

        return (free, total);
    }

    public static string FormatAmount(long? value) =>
        value?.ToString("N0", CultureInfo.InvariantCulture) ?? "-";

    public static string FormatBuilders((int Free, int Total)? builders) =>
        builders is { } b
            ? string.Create(CultureInfo.InvariantCulture, $"{b.Free}/{b.Total}")
            : "-";
}

internal enum BoatWaitResult
{
    Ready,
    Waiting,
    TimedOutRetry,
    Exhausted,
}

internal sealed class VillageHandler(ElixirCartHandler elixirCart)
{
    private bool _initialZoomDone;
    private bool _resourcesRead;
    private long? _switchStartedAt;
    private long? _boatWaitStartedAt;
    private Stopwatch? _missingBattleButtonTimer;

    internal bool IsSwitchTimerActive => _switchStartedAt is not null;

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new(
                nameof(ScreenCatalog.HomeVillageScreen),
                WorkflowPriority.Village,
                ctx =>
                    !Vision.MatchPixels(ctx.Frame, ScreenCatalog.EndBattleButton)
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.HomeVillageScreen),
                (ctx, ct) => HandleVillageAsync(ctx, engine, isBuilderBaseScreen: false, ct)
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.BuilderBaseScreen),
                WorkflowPriority.Village,
                ctx =>
                    !Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBEndBattleButton)
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BuilderBaseScreen),
                (ctx, ct) => HandleVillageAsync(ctx, engine, isBuilderBaseScreen: true, ct)
            )
        );
        engine.RegisterCycleReset(() => _resourcesRead = false);
        engine.RegisterRestartReset(Reset);
    }

    public void Reset()
    {
        _initialZoomDone = false;
        _resourcesRead = false;
        ClearBoatWait();
        _missingBattleButtonTimer = null;
    }

    internal void MarkBoatTapped(long timestamp)
    {
        _boatWaitStartedAt = timestamp;
        _switchStartedAt ??= timestamp;
    }

    internal void ClearBoatWait()
    {
        _boatWaitStartedAt = null;
        _switchStartedAt = null;
    }

    internal BoatWaitResult CheckBoatWait(long nowTicks)
    {
        if (_boatWaitStartedAt is not { } startedAt)
        {
            return BoatWaitResult.Ready;
        }

        if (
            Stopwatch.GetElapsedTime(startedAt, nowTicks).TotalMilliseconds < AppConstants.TimeoutMs
        )
        {
            return BoatWaitResult.Waiting;
        }

        _boatWaitStartedAt = null;
        return RecordSwitchFailure(nowTicks);
    }

    internal BoatWaitResult RecordSwitchFailure(long nowTicks)
    {
        _switchStartedAt ??= nowTicks;
        if (
            Stopwatch.GetElapsedTime(_switchStartedAt.Value, nowTicks).TotalMilliseconds
            >= AppConstants.Timeout2Ms
        )
        {
            _switchStartedAt = null;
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
            ctx.MatchedBaseMode = null;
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
            _resourcesRead = false;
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
            ctx.Logger.Debug("Performing initial village zoom-out");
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

        if (!_resourcesRead)
        {
            var resources = VillageResources.Read(ctx.Frame, cancellationToken);
            ctx.UpdateVillageResources(resources);
            _resourcesRead = true;
        }

        if (
            await ctx
                .Vision.TryClickAsync(ScreenCatalog.BattleButton, ctx.Frame, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            _missingBattleButtonTimer = null;
            ctx.Logger.Info("Opened Battle menu");
            return AppConstants.DelayMs;
        }

        _missingBattleButtonTimer ??= Stopwatch.StartNew();
        if (_missingBattleButtonTimer.ElapsedMilliseconds >= AppConstants.Timeout5Ms)
        {
            ctx.Logger.Debug(
                $"missingElapsed={_missingBattleButtonTimer.Elapsed.TotalSeconds:0.0}s limit={AppConstants.Timeout5Ms / 1000}s"
            );
            _missingBattleButtonTimer = null;
            await ctx.RestartGameAsync(
                    "Battle button not found on village screen",
                    cancellationToken
                )
                .ConfigureAwait(false);
            return 0;
        }

        return AppConstants.DelayMs;
    }

    private async Task<int> SwitchVillageAsync(
        WorkflowContext ctx,
        bool isBuilderBaseScreen,
        CancellationToken cancellationToken
    )
    {
        var source = isBuilderBaseScreen ? "Builder Base" : "Home Village";
        var destination = isBuilderBaseScreen ? "Home Village" : "Builder Base";

        var nowTicks = Stopwatch.GetTimestamp();
        var waitResult = CheckBoatWait(nowTicks);
        if (waitResult == BoatWaitResult.Waiting)
        {
            return AppConstants.DelayMs;
        }

        if (waitResult == BoatWaitResult.Exhausted)
        {
            ctx.Logger.Warn($"Failed to switch from {source} to {destination}");
            ctx.Logger.Debug(
                $"limit={AppConstants.Timeout2Ms / 1000}s retryDelayMs={AppConstants.Delay3Ms}"
            );
            return AppConstants.Delay3Ms;
        }

        if (waitResult == BoatWaitResult.TimedOutRetry)
        {
            var elapsedSeconds = Stopwatch
                .GetElapsedTime(_switchStartedAt!.Value, nowTicks)
                .TotalSeconds;
            ctx.Logger.Warn($"Did not detect {destination} after tapping boat; retrying");
            ctx.Logger.Debug(
                $"elapsed={elapsedSeconds:0.0}s/{AppConstants.Timeout2Ms / 1000}s waitTimeoutMs={AppConstants.TimeoutMs}"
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
            ctx.Logger.Debug($"Tapping boat pos=({pos.X},{pos.Y}) delayMs={AppConstants.DelayMs}");
            await ctx
                .Device.TapAsync(pos.X, pos.Y, AppConstants.DelayMs, cancellationToken)
                .ConfigureAwait(false);
            MarkBoatTapped(Stopwatch.GetTimestamp());
            return AppConstants.DelayMs;
        }

        var failureTicks = Stopwatch.GetTimestamp();
        if (RecordSwitchFailure(failureTicks) == BoatWaitResult.Exhausted)
        {
            ctx.Logger.Warn($"Boat not found in {source}; switch timed out");
            ctx.Logger.Debug($"limit={AppConstants.Timeout2Ms / 1000}s");
            return AppConstants.Delay3Ms;
        }

        var missingElapsedSeconds = Stopwatch
            .GetElapsedTime(_switchStartedAt!.Value, failureTicks)
            .TotalSeconds;
        ctx.Logger.Warn($"Boat not found in {source}; retrying");
        ctx.Logger.Debug($"elapsed={missingElapsedSeconds:0.0}s/{AppConstants.Timeout2Ms / 1000}s");
        return AppConstants.DelayMs;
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
        ctx.Logger.Info("Exiting Builder Base cavern");
        ctx.Logger.Debug(
            $"tunnel={tunnelKind} match=({tunnel.X},{tunnel.Y}) tap=({targetX},{targetY}) offset=({offset.X},{offset.Y},{offset.Width}x{offset.Height}) settleMs={AppConstants.Delay4Ms}"
        );
        await ctx
            .Device.TapAsync(targetX, targetY, AppConstants.DelayMs, cancellationToken)
            .ConfigureAwait(false);
        await Vision.DelayAsync(AppConstants.Delay4Ms, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
