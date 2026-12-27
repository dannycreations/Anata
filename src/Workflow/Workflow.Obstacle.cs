using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal static class ObstacleHandler
{
    private sealed record SimpleModalRule(
        string Name,
        VisionSpec Spec,
        string LogMessage,
        WorkflowPriority Priority = WorkflowPriority.Modal
    );

    private static readonly SimpleModalRule[] FatalRules =
    [
        new(
            nameof(ScreenCatalog.ErrorDialog),
            ScreenCatalog.ErrorDialog,
            "ErrorDialog detected; restarting the game"
        ),
        new(
            nameof(ScreenCatalog.UnableToAttackVillage),
            ScreenCatalog.UnableToAttackVillage,
            "UnableToAttackVillage banner detected; restarting the game"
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
        // Checked last in Modal because MainGrayed only samples 3 edge pixels.
        new(
            nameof(ScreenCatalog.MainGrayed),
            ScreenCatalog.MainGrayed,
            "Dismissing grayed overlay"
        ),
    ];

    public static void Register(WorkflowEngine engine)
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
                        ctx.Logger.Warn(rule.LogMessage);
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
    }
}
