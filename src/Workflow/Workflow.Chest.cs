using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class ChestHandler
{
    private const int ChestTimeoutMs = 10_000;
    private const int ChestPollDelayMs = 1000;

    private enum ChestKind
    {
        SnackPack,
        TreasureChest,
    }

    private ChestKind? _activeChest;
    private string? _activeName;
    private int _taps;
    private Stopwatch? _openTimer;
    private Stopwatch? _missingSince;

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
        _missingSince = null;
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
                        _activeChest = kind;
                        _activeName = displayName;
                    }

                    _missingSince = null;
                    if (_openTimer?.ElapsedMilliseconds >= ChestTimeoutMs)
                    {
                        ctx.Logger.Warn(
                            $"Timed out opening {displayName} limit={ChestTimeoutMs / 1000}s taps={_taps}"
                        );
                        Reset();
                        return 0;
                    }

                    await ctx.Vision.ClickAsync(spec, ct).ConfigureAwait(false);
                    if (_taps == 0)
                    {
                        _openTimer = Stopwatch.StartNew();
                        ctx.Logger.Info($"Opening {displayName}");
                    }

                    _taps++;
                    ctx.Logger.Debug($"chest='{displayName}' tap={_taps}");
                    return ChestPollDelayMs;
                }
            )
        );

    private Task<int> HandleActiveChestMissingAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        _missingSince ??= Stopwatch.StartNew();
        if (_missingSince.ElapsedMilliseconds >= ChestTimeoutMs)
        {
            ctx.Logger.Warn(
                $"Timed out waiting for {_activeName ?? "chest"} reward limit={ChestTimeoutMs / 1000}s"
            );
            Reset();
            return Task.FromResult(0);
        }

        if (_openTimer?.ElapsedMilliseconds >= ChestTimeoutMs)
        {
            ctx.Logger.Warn(
                $"Timed out opening {_activeName ?? "chest"} limit={ChestTimeoutMs / 1000}s taps={_taps}"
            );
            Reset();
            return Task.FromResult(0);
        }

        return Task.FromResult(ChestPollDelayMs);
    }
}
