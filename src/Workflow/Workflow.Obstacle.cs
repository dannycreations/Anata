using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal static class ObstacleHandler
{
    private sealed record SimplePopupRule(string Name, VisionSpec Spec, string LogMessage);

    private static readonly SimplePopupRule[] FatalRules =
    [
        new("ErrorDialog", ScreenCatalog.ErrorDialog, "ErrorDialog detected; restarting the game"),
        new(
            "UnableToAttackVillage",
            ScreenCatalog.UnableToAttackVillage,
            "UnableToAttackVillage banner detected; restarting the game"
        ),
    ];

    private static readonly SimplePopupRule[] ModalRules =
    [
        new("WelcomeBackWindow", ScreenCatalog.WelcomeBackWindow, "Closing Welcome Back popup"),
        new(
            "ItemsDeliveredWindow",
            ScreenCatalog.ItemsDeliveredWindow,
            "Closing Items Delivered popup"
        ),
        new("OffersWindow", ScreenCatalog.OffersWindow, "Closing Offers dialog"),
        new("ChatWindow", ScreenCatalog.ChatWindow, "Closing chat window"),
        new("RaidWeekend", ScreenCatalog.RaidWeekend, "Closing Raid Weekend results"),
        new("LeagueOverview", ScreenCatalog.LeagueOverview, "Closing League Overview results"),
        new(
            "BBStarBonusClaimButton",
            ScreenCatalog.BBStarBonusClaimButton,
            "Claiming Builder Base Star Bonus"
        ),
        // Checked last in Modal because MainGrayed only samples 3 edge pixels.
        new("MainGrayed", ScreenCatalog.MainGrayed, "Dismissing grayed overlay"),
    ];

    public static void Register(WorkflowEngine engine)
    {
        engine.Register(
            new ScreenRule(
                "GemWindow",
                WorkflowPriority.Early,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.GemWindow),
                async (ctx, ct) =>
                {
                    await ctx.Vision.ClickAsync(ScreenCatalog.GemWindow, ct).ConfigureAwait(false);
                    ctx.Logger.Info("Closing gem window");
                    return 0;
                }
            )
        );

        foreach (var rule in FatalRules)
        {
            engine.Register(
                new ScreenRule(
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
                new ScreenRule(
                    rule.Name,
                    WorkflowPriority.Modal,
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
