using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal static class EndBattleHandler
{
    internal static readonly int ReportDelayMs = AppConstants.Delay4Ms + 1000;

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
                    ctx.Logger.Info(
                        $"Waiting {ReportDelayMs / 1000}s for end-of-battle report to settle"
                    );
                    await Vision.DelayAsync(ReportDelayMs, ct).ConfigureAwait(false);
                    var settledFrame = await ctx.Vision.CaptureAsync(ct).ConfigureAwait(false);
                    if (!Vision.MatchPixels(settledFrame, ScreenCatalog.EndBattlePopup))
                    {
                        ctx.Logger.Debug("End-of-battle popup no longer visible after settle wait");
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
            .ReadAsync(
                ct => ctx.Vision.CaptureAsync(ct),
                cancellationToken,
                initialFrame: settledFrame,
                bonusSettleDelay: TimeSpan.Zero
            )
            .ConfigureAwait(false);

        if (report is null)
        {
            ctx.Logger.Warn("Could not read the Home Village end battle report");
            return;
        }

        if (ctx.LastDamage is { } lastDamage)
        {
            report = report with { Damage = lastDamage };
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
    long BonusPercent,
    long? BonusGold,
    long? BonusElixir,
    long? BonusDarkElixir,
    int? Damage = null
);

internal static class EndBattleReport
{
    public static async Task<EndBattleResult?> ReadAsync(
        Func<CancellationToken, Task<ImageFrame>> capture,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null,
        ImageFrame? initialFrame = null,
        TimeSpan? bonusSettleDelay = null
    )
    {
        var limit = timeout ?? TimeSpan.FromMilliseconds(AppConstants.TimeoutMs);
        var settleDelay = bonusSettleDelay
            ?? TimeSpan.FromMilliseconds(EndBattleHandler.ReportDelayMs);
        var timer = Stopwatch.StartNew();
        var frame = initialFrame;
        var bonusSettlePending = false;
        while (true)
        {
            frame ??= await capture(cancellationToken).ConfigureAwait(false);
            if (TryReadCore(frame, out var gold, out var elixir, out var stars))
            {
                // Bonus loot is only presented on reports with at least one star.
                var bonusPercent =
                    stars >= 1
                        ? Reader.ReadBonusPercent(frame, ScreenCatalog.EndBattleBonusPercent)
                        : 0L;
                if (settleDelay > TimeSpan.Zero && !bonusSettlePending && bonusPercent > 0)
                {
                    bonusSettlePending = true;
                    await Vision
                        .DelayAsync((int)settleDelay.TotalMilliseconds, cancellationToken)
                        .ConfigureAwait(false);
                    frame = await capture(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                return CompleteReport(frame, gold, elixir, stars, bonusPercent);
            }

            if (timer.Elapsed >= limit)
            {
                return null;
            }

            frame = null;
            await Vision.DelayAsync(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);
        }
    }

    public static bool TryRead(ImageFrame frame, out EndBattleResult report)
    {
        if (!TryReadCore(frame, out var gold, out var elixir, out var stars))
        {
            report = null!;
            return false;
        }

        // Bonus loot is only presented on reports with at least one star.
        var bonusPercent =
            stars >= 1 ? Reader.ReadBonusPercent(frame, ScreenCatalog.EndBattleBonusPercent) : 0L;
        report = CompleteReport(frame, gold, elixir, stars, bonusPercent);
        return true;
    }

    private static EndBattleResult CompleteReport(
        ImageFrame frame,
        long gold,
        long elixir,
        int stars,
        long bonusPercent
    )
    {
        var darkElixir = ReadOptionalLoot(frame);
        long? bonusGold = null;
        long? bonusElixir = null;
        long? bonusDarkElixir = null;

        if (bonusPercent > 0)
        {
            var readBonusGold = Reader.ReadLoot(frame, ScreenCatalog.EndBattleBonusGold);
            var readBonusElixir = Reader.ReadLoot(frame, ScreenCatalog.EndBattleBonusElixir);
            if (readBonusGold.Valid && readBonusElixir.Valid)
            {
                bonusGold = readBonusGold.Value;
                bonusElixir = readBonusElixir.Value;

                if (Vision.MatchPixels(frame, ScreenCatalog.EndBattleBonusHasDarkElixir))
                {
                    var readBonusDark = Reader.ReadLoot(
                        frame,
                        ScreenCatalog.EndBattleBonusDarkElixir
                    );
                    if (readBonusDark.Valid)
                    {
                        bonusDarkElixir = readBonusDark.Value;
                    }
                }
            }
        }

        return new EndBattleResult(
            gold,
            elixir,
            darkElixir,
            stars,
            bonusPercent,
            bonusGold,
            bonusElixir,
            bonusDarkElixir
        );
    }

    public static void Log(Logger logger, EndBattleResult report)
    {
        logger.Info(
            $"End battle: stars={report.Stars}, "
                + $"loot G={VillageResources.FormatAmount(report.Gold)} E={VillageResources.FormatAmount(report.Elixir)} "
                + $"DE={VillageResources.FormatAmount(report.DarkElixir)}"
                + (report.Damage is { } value ? $" damage={value}%" : string.Empty)
        );

        if (report.BonusPercent <= 0)
        {
            return;
        }

        logger.Info(
            $"Bonus: {report.BonusPercent}% "
                + $"G={VillageResources.FormatAmount(report.BonusGold)} "
                + $"E={VillageResources.FormatAmount(report.BonusElixir)} "
                + $"DE={VillageResources.FormatAmount(report.BonusDarkElixir)}"
        );
    }

    private static bool TryReadCore(ImageFrame frame, out long gold, out long elixir, out int stars)
    {
        var goldRead = Reader.ReadLoot(frame, ScreenCatalog.EndBattleGold);
        gold = goldRead.Value;
        if (!goldRead.Valid)
        {
            elixir = 0;
            stars = 0;
            return false;
        }

        var elixirRead = Reader.ReadLoot(frame, ScreenCatalog.EndBattleElixir);
        elixir = elixirRead.Value;
        if (!elixirRead.Valid)
        {
            stars = 0;
            return false;
        }

        stars = CountStars(frame);
        return true;
    }

    private static long? ReadOptionalLoot(ImageFrame frame)
    {
        if (!Vision.MatchPixels(frame, ScreenCatalog.EndBattleHasDarkElixir))
        {
            return null;
        }

        var read = Reader.ReadLoot(frame, ScreenCatalog.EndBattleDarkElixir);
        return read.Valid ? read.Value : null;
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
