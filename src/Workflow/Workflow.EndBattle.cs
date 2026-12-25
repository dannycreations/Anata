using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal static class EndBattleHandler
{
    public static void Register(WorkflowEngine engine)
    {
        engine.Register(
            new ScreenRule(
                "EndBattleOkayButton",
                WorkflowPriority.EndBattle,
                ctx =>
                    ctx.SurrenderRequested
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.EndBattleOkayButton),
                async (ctx, ct) =>
                {
                    await ctx
                        .Vision.ClickAsync(ScreenCatalog.EndBattleOkayButton, ct)
                        .ConfigureAwait(false);
                    ctx.Logger.Info("Confirming battle surrender");

                    return WorkflowEngine.PollMs;
                }
            )
        );
        engine.Register(
            new ScreenRule(
                "EndBattleScene",
                WorkflowPriority.EndBattle,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.EndBattleScene),
                (ctx, ct) =>
                    DismissEndScreenAsync(
                        ctx,
                        engine,
                        ScreenCatalog.EndBattleScene,
                        "Dismissing end-of-battle screen",
                        ct
                    )
            )
        );
        engine.Register(
            new ScreenRule(
                "BBEndBattleScene",
                WorkflowPriority.EndBattle,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBEndBattleScene),
                (ctx, ct) =>
                    DismissEndScreenAsync(
                        ctx,
                        engine,
                        ScreenCatalog.BBEndBattleScene,
                        "Dismissing Builder Base end-of-battle screen",
                        ct
                    )
            )
        );
    }

    private static async Task<int> DismissEndScreenAsync(
        WorkflowContext ctx,
        WorkflowEngine engine,
        VisionSpec spec,
        string logMessage,
        CancellationToken cancellationToken
    )
    {
        await ctx.Vision.ClickAsync(spec, cancellationToken).ConfigureAwait(false);
        ctx.Logger.Info(logMessage);

        if (ctx.BattleEntered)
        {
            ctx.PendingReturnHomeConfirm = true;
        }

        ctx.SurrenderRequested = false;
        ctx.AwaitingMainScreenAfterEndBattle = true;
        engine.ResetCycleState();
        return WorkflowEngine.PollMs;
    }
}
