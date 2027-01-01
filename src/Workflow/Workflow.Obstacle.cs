using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class ObstacleHandler
{
    private sealed record SimpleModalRule(
        string Name,
        VisionSpec Spec,
        string LogMessage,
        WorkflowPriority Priority = WorkflowPriority.Modal
    );

    private static readonly SimpleModalRule[] FatalRules =
    [
        new(nameof(ScreenCatalog.ErrorDialog), ScreenCatalog.ErrorDialog, "ErrorDialog detected"),
        new(
            nameof(ScreenCatalog.UnableToAttackVillage),
            ScreenCatalog.UnableToAttackVillage,
            "UnableToAttackVillage banner detected"
        ),
    ];

    private static readonly SimpleModalRule[] ModalRules =
    [
        new(
            nameof(ScreenCatalog.GemWindow),
            ScreenCatalog.GemWindow,
            "Closing gem window",
            WorkflowPriority.Early
        ),
        new(
            nameof(ScreenCatalog.WelcomeBackWindow),
            ScreenCatalog.WelcomeBackWindow,
            "Closing Welcome Back window"
        ),
        new(
            nameof(ScreenCatalog.ItemsDeliveredWindow),
            ScreenCatalog.ItemsDeliveredWindow,
            "Closing Items Delivered window"
        ),
        new(
            nameof(ScreenCatalog.OffersWindow),
            ScreenCatalog.OffersWindow,
            "Closing Offers window"
        ),
        new(
            nameof(ScreenCatalog.GoldPassWindow),
            ScreenCatalog.GoldPassWindow,
            "Closing Gold Pass window"
        ),
        new(nameof(ScreenCatalog.ChatWindow), ScreenCatalog.ChatWindow, "Closing chat window"),
        new(
            nameof(ScreenCatalog.RaidWeekendWindow),
            ScreenCatalog.RaidWeekendWindow,
            "Closing Raid Weekend results"
        ),
        new(
            nameof(ScreenCatalog.LeagueOverviewWindow),
            ScreenCatalog.LeagueOverviewWindow,
            "Closing League Overview results"
        ),
        new(
            nameof(ScreenCatalog.BBStarBonusWindow),
            ScreenCatalog.BBStarBonusWindow,
            "Claiming Star Bonus reward"
        ),
    ];

    private Stopwatch? _liveReplayTimer;

    public void Register(WorkflowEngine engine)
    {
        foreach (var rule in FatalRules)
        {
            engine.Register(
                new(
                    rule.Name,
                    WorkflowPriority.Fatal,
                    ctx => Vision.MatchPixels(ctx.Frame, rule.Spec),
                    async (ctx, ct) =>
                    {
                        await ctx.RestartGameAsync(rule.LogMessage, ct).ConfigureAwait(false);
                        return 0;
                    }
                )
            );
        }

        foreach (var rule in ModalRules)
        {
            engine.Register(
                new(
                    rule.Name,
                    rule.Priority,
                    ctx => Vision.MatchPixels(ctx.Frame, rule.Spec),
                    async (ctx, ct) =>
                    {
                        await ctx.Vision.ClickAsync(rule.Spec, ct).ConfigureAwait(false);
                        ctx.Logger.Info(rule.LogMessage);
                        return 0;
                    }
                )
            );
        }

        engine.Register(
            new(
                nameof(ScreenCatalog.LiveReplayEndScreen),
                WorkflowPriority.Modal,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.LiveReplayEndScreen),
                async (ctx, ct) =>
                {
                    await ctx
                        .Vision.ClickAsync(ScreenCatalog.LiveReplayEndScreen, ct)
                        .ConfigureAwait(false);
                    OnLiveReplayAbsent(ctx.Logger);
                    ctx.Logger.Info("Closing live replay end screen");
                    return 0;
                }
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.LiveReplayScreen),
                WorkflowPriority.LiveReplay,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.LiveReplayScreen),
                HandleLiveReplayAsync
            )
        );
        engine.RegisterRestartReset(Reset);
    }

    public void OnLiveReplayAbsent(Logger logger)
    {
        if (_liveReplayTimer is not { } timer)
        {
            return;
        }

        logger.Debug($"Live replay ended elapsed={timer.Elapsed.TotalSeconds:0.0}s");
        _liveReplayTimer = null;
    }

    public void Reset() => _liveReplayTimer = null;

    private async Task<int> HandleLiveReplayAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        (_liveReplayTimer, var delayMs) = await WorkflowEngine
            .HandleWaitTimeoutAsync(
                ctx,
                _liveReplayTimer,
                AppConstants.Timeout6Ms,
                "Live replay in progress; waiting",
                "Live replay stayed active past timeout",
                cancellationToken
            )
            .ConfigureAwait(false);
        return delayMs;
    }
}
