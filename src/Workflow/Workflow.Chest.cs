using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class ChestHandler
{
    private enum ChestKind
    {
        HoggyBank,
        SnackPack,
        TreasureChest,
        ClashOfCard,
    }

    private ChestKind? _activeChest;
    private int _taps;
    private Stopwatch? _openTimer;

    public bool IsActive => _activeChest is not null;

    public void Register(WorkflowEngine engine)
    {
        RegisterReward(
            engine,
            nameof(ScreenCatalog.StarBonusWindow),
            ScreenCatalog.StarBonusWindow,
            "Claiming Star Bonus reward"
        );
        RegisterReward(
            engine,
            nameof(ScreenCatalog.SnackPackRewardScreen),
            ScreenCatalog.SnackPackRewardScreen,
            "Closing Snack Pack reward"
        );
        RegisterReward(
            engine,
            nameof(ScreenCatalog.TreasureChestRewardScreen),
            ScreenCatalog.TreasureChestRewardScreen,
            "Closing Treasure Chest reward"
        );
        RegisterReward(
            engine,
            nameof(ScreenCatalog.HoggyBankRewardScreen),
            ScreenCatalog.HoggyBankRewardScreen,
            "Closing Hoggy Bank reward"
        );
        RegisterReward(
            engine,
            nameof(ScreenCatalog.ClashOfCardRewardScreen),
            ScreenCatalog.ClashOfCardRewardScreen,
            "Closing Clash of Card reward"
        );
        RegisterChest(
            engine,
            nameof(ScreenCatalog.SnackPackScreen),
            ChestKind.SnackPack,
            ScreenCatalog.SnackPackScreen
        );
        RegisterChest(
            engine,
            nameof(ScreenCatalog.TreasureChestScreen),
            ChestKind.TreasureChest,
            ScreenCatalog.TreasureChestScreen
        );
        RegisterChest(
            engine,
            nameof(ScreenCatalog.HoggyBankScreen),
            ChestKind.HoggyBank,
            ScreenCatalog.HoggyBankScreen
        );
        RegisterChest(
            engine,
            nameof(ScreenCatalog.ClashOfCardScreen),
            ChestKind.ClashOfCard,
            ScreenCatalog.ClashOfCardScreen
        );
        engine.Register(
            new(
                "ChestActiveWait",
                WorkflowPriority.Chest,
                _ => _activeChest is not null,
                HandleActiveChestMissingAsync
            )
        );
        engine.RegisterRestartReset(Reset);
    }

    public void Reset()
    {
        _activeChest = null;
        _taps = 0;
        _openTimer = null;
    }

    private void RegisterReward(
        WorkflowEngine engine,
        string ruleName,
        VisionSpec spec,
        string logMessage
    ) =>
        engine.Register(
            new(
                ruleName,
                WorkflowPriority.Chest,
                ctx => Vision.MatchPixels(ctx.Frame, spec),
                async (ctx, ct) =>
                {
                    await ctx.Vision.ClickAsync(spec, ct).ConfigureAwait(false);
                    ctx.Logger.Info(logMessage);
                    Reset();
                    return 0;
                }
            )
        );

    private void RegisterChest(
        WorkflowEngine engine,
        string ruleName,
        ChestKind kind,
        VisionSpec spec
    )
    {
        engine.Register(
            new(
                ruleName,
                WorkflowPriority.Chest,
                ctx => Vision.MatchPixels(ctx.Frame, spec),
                async (ctx, ct) =>
                {
                    if (_activeChest != kind)
                    {
                        Reset();
                    }
                    else if (_openTimer?.ElapsedMilliseconds >= AppConstants.Timeout3Ms)
                    {
                        return await RestartOnTimeoutAsync(ctx, ct).ConfigureAwait(false);
                    }

                    await ctx.Vision.ClickAsync(spec, ct).ConfigureAwait(false);
                    if (_activeChest != kind)
                    {
                        _activeChest = kind;
                        _openTimer = Stopwatch.StartNew();
                        ctx.Logger.Info("Opening chest");
                    }

                    _taps++;
                    ctx.Logger.Debug($"kind={kind} tap={_taps}");
                    return AppConstants.Delay3Ms;
                }
            )
        );
    }

    private Task<int> HandleActiveChestMissingAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    ) =>
        _openTimer?.ElapsedMilliseconds >= AppConstants.Timeout3Ms
            ? RestartOnTimeoutAsync(ctx, cancellationToken)
            : Task.FromResult(AppConstants.Delay3Ms);

    private async Task<int> RestartOnTimeoutAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        var kind = _activeChest;
        var taps = _taps;
        Reset();
        ctx.Logger.Debug($"kind={kind} limit={AppConstants.Timeout3Ms / 1000}s taps={taps}");
        await ctx.RestartGameAsync("Timed out opening chest", cancellationToken)
            .ConfigureAwait(false);
        return 0;
    }
}
