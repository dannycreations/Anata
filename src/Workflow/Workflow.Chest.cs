using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class ChestHandler
{
    private const int ChestTimeoutMs = 30_000;
    private const int ChestTapDelayMs = 500;
    private const int ChestWaitDelayMs = 1000;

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
            "StarBonusClaimButton",
            ScreenCatalog.StarBonusClaimButton,
            "Claiming Star Bonus reward"
        );
        RegisterReward(
            engine,
            "SnackPackRewardButton",
            ScreenCatalog.SnackPackRewardButton,
            "Closing Snack Pack reward"
        );
        RegisterReward(
            engine,
            "TreasureChestRewardButton",
            ScreenCatalog.TreasureChestRewardButton,
            "Closing Treasure Chest reward"
        );
        RegisterChest(
            engine,
            "SnackPackScreen",
            ChestKind.SnackPack,
            "Snack Pack chest",
            ScreenCatalog.SnackPackScreen
        );
        RegisterChest(
            engine,
            "TreasureChestScreen",
            ChestKind.TreasureChest,
            "Treasure chest",
            ScreenCatalog.TreasureChestScreen
        );
        engine.Register(
            new ScreenRule(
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
            new ScreenRule(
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
            new ScreenRule(
                ruleName,
                WorkflowPriority.Chest,
                ctx => Vision.MatchPixels(ctx.Frame, spec),
                async (ctx, ct) =>
                {
                    if (_activeChest != kind)
                    {
                        Reset();
                    }
                    else if (_openTimer?.ElapsedMilliseconds >= ChestTimeoutMs)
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
                    return ChestTapDelayMs;
                }
            )
        );

    private Task<int> HandleActiveChestMissingAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    ) =>
        _openTimer?.ElapsedMilliseconds >= ChestTimeoutMs
            ? RestartOnTimeoutAsync(ctx, _activeName ?? "chest", cancellationToken)
            : Task.FromResult(ChestWaitDelayMs);

    private async Task<int> RestartOnTimeoutAsync(
        WorkflowContext ctx,
        string name,
        CancellationToken cancellationToken
    )
    {
        var taps = _taps;
        Reset();
        await ctx.RestartGameAsync(
                $"Timed out opening {name} limit={ChestTimeoutMs / 1000}s taps={taps}",
                cancellationToken
            )
            .ConfigureAwait(false);
        return 0;
    }
}
