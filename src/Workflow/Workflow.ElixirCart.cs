using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class ElixirCartHandler
{
    private const int CycleInterval = 5;

    private int _completedCycles;
    private bool _due;
    private bool _closeAfterClaim;

    public bool IsDue => _due;

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new(
                nameof(ScreenCatalog.BBElixirCartWindow),
                WorkflowPriority.Modal,
                ctx =>
                    ctx.BuilderBase
                    && _closeAfterClaim
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBElixirCartWindow),
                (ctx, ct) => CloseWindowAsync(ctx, windowVerified: true, ct)
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.BBElixirCartCollectButton),
                WorkflowPriority.Modal,
                ctx =>
                    ctx.BuilderBase
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBElixirCartCollectButton),
                CollectAsync
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.BBElixirCartCollectButtonUnavailable),
                WorkflowPriority.Modal,
                ctx =>
                    ctx.BuilderBase
                    && Vision.MatchPixels(
                        ctx.Frame,
                        ScreenCatalog.BBElixirCartCollectButtonUnavailable
                    ),
                (ctx, ct) =>
                {
                    ctx.Logger.Info("Elixir Cart is empty; closing window");
                    return CloseWindowAsync(ctx, windowVerified: false, ct);
                }
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.BBElixirCartWindow),
                WorkflowPriority.Modal,
                ctx =>
                    ctx.BuilderBase
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBElixirCartWindow),
                (ctx, ct) =>
                {
                    ctx.Logger.Warn(
                        "Elixir Cart claim button not matched and empty state not confirmed; closing window"
                    );
                    return CloseWindowAsync(ctx, windowVerified: true, ct);
                }
            )
        );
        engine.RegisterCycleReset(() => _closeAfterClaim = false);
    }

    public void RecordCompletedCycle(Logger logger)
    {
        _completedCycles++;
        if (_completedCycles % CycleInterval == 0)
        {
            _due = true;
            logger.Debug(
                $"Scheduled Elixir Cart collection for next cycle completedCycles={_completedCycles} interval={CycleInterval}"
            );
        }
    }

    public async Task<bool> TryOpenOnVillageAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        _due = false;
        ctx.Logger.Info("Zooming out to check Elixir Cart");
        var frame = await ctx.ZoomOutAsync(cancellationToken).ConfigureAwait(false);
        if (ctx.State.ShouldStop(cancellationToken))
        {
            return false;
        }

        frame ??= await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var cartMatch = ctx.Vision.SearchBest(
            ScreenCatalog.BBElixirCartSpecs,
            frame,
            cancellationToken
        );
        if (cartMatch is null)
        {
            ctx.Logger.Debug("Elixir Cart template not matched on current frame");
            return false;
        }

        ctx.Logger.Debug(
            $"Matched '{cartMatch.Key}' center=({cartMatch.Center.X},{cartMatch.Center.Y}) score={cartMatch.Score:0.00} delayMs={AppConstants.Delay3Ms}"
        );
        await ctx
            .Device.TapAsync(
                cartMatch.Center.X,
                cartMatch.Center.Y,
                AppConstants.Delay3Ms,
                cancellationToken
            )
            .ConfigureAwait(false);
        return true;
    }

    private async Task<int> CollectAsync(WorkflowContext ctx, CancellationToken cancellationToken)
    {
        await ctx
            .Vision.ClickAsync(ScreenCatalog.BBElixirCartCollectButton, cancellationToken)
            .ConfigureAwait(false);
        ctx.Logger.Info("Claimed Elixir Cart");
        _closeAfterClaim = true;

        return AppConstants.DelayMs;
    }

    private async Task<int> CloseWindowAsync(
        WorkflowContext ctx,
        bool windowVerified,
        CancellationToken cancellationToken
    )
    {
        _closeAfterClaim = false;
        if (windowVerified)
        {
            await ctx
                .Vision.ClickAsync(ScreenCatalog.BBElixirCartWindow, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (
            !await ctx
                .Vision.TryClickAsync(
                    ScreenCatalog.BBElixirCartWindow,
                    ctx.Frame,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            ctx.Logger.Warn("Failed to close Elixir Cart window");
            return AppConstants.DelayMs;
        }

        ctx.Logger.Info("Closed Elixir Cart window");
        return AppConstants.DelayMs;
    }
}
