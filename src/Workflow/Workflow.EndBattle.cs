using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal static class EndBattleHandler
{
    private const int ReportDelayMs = AppConstants.Delay4Ms + 1000;

    public static void Register(WorkflowEngine engine)
    {
        engine.Register(
            new(
                nameof(ScreenCatalog.EndBattleOkayButton),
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

                    return AppConstants.DelayMs;
                }
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.EndBattlePopup),
                WorkflowPriority.EndBattle,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.EndBattlePopup),
                async (ctx, ct) =>
                {
                    ctx.Logger.Info("Waiting for end-of-battle report to settle");
                    ctx.Logger.Debug($"settleDelayMs={ReportDelayMs}");
                    await Vision.DelayAsync(ReportDelayMs, ct).ConfigureAwait(false);
                    var settledFrame = await ctx.Vision.CaptureAsync(ct).ConfigureAwait(false);
                    if (!Vision.MatchPixels(settledFrame, ScreenCatalog.EndBattlePopup))
                    {
                        ctx.Logger.Debug("End-of-battle popup disappeared during settle wait");
                        return 0;
                    }

                    await ReportEndBattleAsync(ctx, settledFrame, ct).ConfigureAwait(false);
                    return await DismissEndScreenAsync(
                            ctx,
                            engine,
                            ScreenCatalog.EndBattlePopup,
                            "Dismissing end-of-battle popup",
                            ct
                        )
                        .ConfigureAwait(false);
                }
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.BBEndBattlePopup),
                WorkflowPriority.EndBattle,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBEndBattlePopup),
                (ctx, ct) =>
                    DismissEndScreenAsync(
                        ctx,
                        engine,
                        ScreenCatalog.BBEndBattlePopup,
                        "Dismissing end-of-battle popup",
                        ct
                    )
            )
        );
    }

    private static async Task ReportEndBattleAsync(
        WorkflowContext ctx,
        ImageFrame settledFrame,
        CancellationToken cancellationToken
    )
    {
        var report = await EndBattleReport
            .ReadAsync(ctx.Vision.CaptureAsync, settledFrame, cancellationToken)
            .ConfigureAwait(false);

        if (report is null)
        {
            ctx.Logger.Warn("Could not read Home Village end-of-battle report");
            return;
        }

        EndBattleReport.Log(ctx.Logger, report);
        ctx.RecordAttack(report);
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
        ctx.MatchedBaseMode = null;
        engine.ResetCycleState();
        return AppConstants.DelayMs;
    }
}

internal sealed record EndBattleResult(
    long Gold,
    long Elixir,
    long? DarkElixir,
    int Stars,
    int? Damage,
    long BonusPercent,
    long? BonusGold,
    long? BonusElixir,
    long? BonusDarkElixir
);

internal static class EndBattleReport
{
    public static async Task<EndBattleResult?> ReadAsync(
        Func<CancellationToken, Task<ImageFrame>> capture,
        ImageFrame initialFrame,
        CancellationToken cancellationToken
    )
    {
        var timer = Stopwatch.StartNew();
        ImageFrame? frame = initialFrame;
        while (true)
        {
            frame ??= await capture(cancellationToken).ConfigureAwait(false);
            if (TryReadCore(frame, cancellationToken, out var gold, out var elixir, out var stars))
            {
                return CompleteReport(frame, gold, elixir, stars, cancellationToken);
            }

            if (timer.ElapsedMilliseconds >= AppConstants.TimeoutMs)
            {
                return null;
            }

            frame = null;
            await Vision.DelayAsync(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private static EndBattleResult CompleteReport(
        ImageFrame frame,
        long gold,
        long elixir,
        int stars,
        CancellationToken cancellationToken
    )
    {
        var darkElixir = Vision.MatchPixels(frame, ScreenCatalog.EndBattleHasDarkElixir)
            ? Reader.ReadNumber(frame, ScreenCatalog.EndBattleDarkElixir, cancellationToken)
            : null;
        int? damage = Reader.ReadNumber(frame, ScreenCatalog.EndBattlePercent, cancellationToken)
            is { } percent
                and <= 100
            ? (int)percent
            : null;
        // Bonus loot is only presented on reports with at least one star.
        var bonusPercent =
            stars >= 1
                ? Reader.ReadNumber(frame, ScreenCatalog.EndBattleBonusPercent, cancellationToken)
                    ?? 0L
                : 0L;
        long? bonusGold = null;
        long? bonusElixir = null;
        long? bonusDarkElixir = null;

        if (
            bonusPercent > 0
            && Reader.ReadNumber(frame, ScreenCatalog.EndBattleBonusGold, cancellationToken)
                is { } readBonusGold
            && Reader.ReadNumber(frame, ScreenCatalog.EndBattleBonusElixir, cancellationToken)
                is { } readBonusElixir
        )
        {
            bonusGold = readBonusGold;
            bonusElixir = readBonusElixir;
            if (Vision.MatchPixels(frame, ScreenCatalog.EndBattleBonusHasDarkElixir))
            {
                bonusDarkElixir = Reader.ReadNumber(
                    frame,
                    ScreenCatalog.EndBattleBonusDarkElixir,
                    cancellationToken
                );
            }
        }

        return new EndBattleResult(
            gold,
            elixir,
            darkElixir,
            stars,
            damage,
            bonusPercent,
            bonusGold,
            bonusElixir,
            bonusDarkElixir
        );
    }

    public static void Log(Logger logger, EndBattleResult report)
    {
        logger.Info(
            $"End battle: stars={report.Stars} "
                + $"G={VillageResources.FormatAmount(report.Gold)} "
                + $"E={VillageResources.FormatAmount(report.Elixir)} "
                + $"DE={VillageResources.FormatAmount(report.DarkElixir)}"
                + (report.Damage is { } value ? $" damage={value}%" : string.Empty)
        );

        if (report.BonusPercent <= 0)
        {
            return;
        }

        logger.Info(
            $"Bonus ({report.BonusPercent}%): "
                + $"G={VillageResources.FormatAmount(report.BonusGold)} "
                + $"E={VillageResources.FormatAmount(report.BonusElixir)} "
                + $"DE={VillageResources.FormatAmount(report.BonusDarkElixir)}"
        );
    }

    private static bool TryReadCore(
        ImageFrame frame,
        CancellationToken cancellationToken,
        out long gold,
        out long elixir,
        out int stars
    )
    {
        if (Reader.ReadNumber(frame, ScreenCatalog.EndBattleGold, cancellationToken) is not { } g)
        {
            gold = 0;
            elixir = 0;
            stars = 0;
            return false;
        }

        if (Reader.ReadNumber(frame, ScreenCatalog.EndBattleElixir, cancellationToken) is not { } e)
        {
            gold = 0;
            elixir = 0;
            stars = 0;
            return false;
        }

        gold = g;
        elixir = e;
        stars = CountStars(frame);
        return true;
    }

    private static int CountStars(ImageFrame frame)
    {
        var stars = 0;
        if (Vision.MatchPixels(frame, ScreenCatalog.EndBattleStar1))
        {
            stars++;
        }

        if (Vision.MatchPixels(frame, ScreenCatalog.EndBattleStar2))
        {
            stars++;
        }

        if (Vision.MatchPixels(frame, ScreenCatalog.EndBattleStar3))
        {
            stars++;
        }

        return stars;
    }
}
