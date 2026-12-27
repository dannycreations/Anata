using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class ChestHandler
{
    private enum ChestKind
    {
        SnackPack,
        TreasureChest,
    }

    private ChestKind? _activeChest;
    private string? _activeName;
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
        RegisterChest(
            engine,
            nameof(ScreenCatalog.SnackPackScreen),
            ChestKind.SnackPack,
            "Snack Pack chest",
            ScreenCatalog.SnackPackScreen
        );
        RegisterChest(
            engine,
            nameof(ScreenCatalog.TreasureChestScreen),
            ChestKind.TreasureChest,
            "Treasure chest",
            ScreenCatalog.TreasureChestScreen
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
        _activeName = null;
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
        string displayName,
        VisionSpec spec
    ) =>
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
                        return await RestartOnTimeoutAsync(ctx, displayName, ct)
                            .ConfigureAwait(false);
                    }

                    await ctx.Vision.ClickAsync(spec, ct).ConfigureAwait(false);
                    if (_activeChest != kind)
                    {
                        _activeChest = kind;
                        _activeName = displayName;
                        _openTimer = Stopwatch.StartNew();
                        ctx.Logger.Info($"Opening {displayName}");
                    }

                    _taps++;
                    ctx.Logger.Debug($"chest='{displayName}' tap={_taps}");
                    return AppConstants.Delay3Ms;
                }
            )
        );

    private Task<int> HandleActiveChestMissingAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    ) =>
        _openTimer?.ElapsedMilliseconds >= AppConstants.Timeout3Ms
            ? RestartOnTimeoutAsync(ctx, _activeName ?? "chest", cancellationToken)
            : Task.FromResult(AppConstants.Delay3Ms);

    private async Task<int> RestartOnTimeoutAsync(
        WorkflowContext ctx,
        string name,
        CancellationToken cancellationToken
    )
    {
        var taps = _taps;
        Reset();
        await ctx.RestartGameAsync(
                $"Timed out opening {name} limit={AppConstants.Timeout3Ms / 1000}s taps={taps}",
                cancellationToken
            )
            .ConfigureAwait(false);
        return 0;
    }
}
