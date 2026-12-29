using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal enum MatchMode
{
    DeadBase = 0,
    LiveBase = 1,
}

internal sealed partial class HomeVillageWorkflow
{
    private const int FilterMatchAnd = 1;
    private const int FilterMatchOr = 2;
    private const int FilterMatchPlus = 3;

    private int _searchCount;
    private Stopwatch? _waitTimer;
    private string? _waitReason;
    private long _lastWaitLogMs;
    private Stopwatch? _findUnavailableTimer;

    private void RegisterMatchmaking(WorkflowEngine engine)
    {
        engine.Register(
            new(
                "HomeVillageScouting",
                WorkflowPriority.Battle,
                ctx =>
                    !ctx.BuilderBase
                    && !_baseAccepted
                    && _battle is null
                    && !ctx.SurrenderRequested
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.NextButton),
                HandleNextButtonScoutingAsync
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.SearchingForOpponents),
                WorkflowPriority.Waiting,
                ctx =>
                    !ctx.BuilderBase
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.SearchingForOpponents),
                HandleSearchingForOpponentsAsync
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.ArmyAttackButton),
                WorkflowPriority.Navigation,
                ctx =>
                    !ctx.BuilderBase
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.ArmyAttackButton),
                HandleArmyAttackButtonAsync
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.FindMatchButton),
                WorkflowPriority.Navigation,
                ctx =>
                    !ctx.BuilderBase
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.FindMatchButton),
                HandleFindMatchButtonAsync
            )
        );
        engine.Register(
            new(
                nameof(ScreenCatalog.FindMatchButtonUnavailable),
                WorkflowPriority.Navigation,
                ctx =>
                    !ctx.BuilderBase
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.FindMatchButtonUnavailable),
                HandleFindMatchUnavailableAsync
            )
        );
    }

    private void ResetMatchmakingState()
    {
        _searchCount = 0;
        ResetMatchmakingWait();
        ResetFindUnavailable();
    }

    private void ResetMatchmakingWait()
    {
        _waitReason = null;
        _waitTimer = null;
        _lastWaitLogMs = 0;
    }

    private void ResetFindUnavailable() => _findUnavailableTimer = null;

    private async Task<int> HandleFindMatchButtonAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        await ctx
            .Vision.ClickAsync(ScreenCatalog.FindMatchButton, cancellationToken)
            .ConfigureAwait(false);
        ctx.Logger.Info("Started Home Village matchmaking");
        if (_findUnavailableTimer is { } timer)
        {
            ctx.Logger.Debug($"Find button became available elapsedMs={timer.ElapsedMilliseconds}");
        }
        ResetFindUnavailable();
        ResetMatchmakingWait();

        return AppConstants.DelayMs;
    }

    private async Task<int> HandleFindMatchUnavailableAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        (_findUnavailableTimer, var delayMs) = await WorkflowEngine
            .HandleFindUnavailableAsync(
                ctx,
                _findUnavailableTimer,
                AppConstants.Timeout6Ms,
                cancellationToken
            )
            .ConfigureAwait(false);
        return delayMs;
    }

    private async Task<int> HandleArmyAttackButtonAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ResetFindUnavailable();
        await ctx
            .Vision.ClickAsync(ScreenCatalog.ArmyAttackButton, cancellationToken)
            .ConfigureAwait(false);
        ctx.Logger.Info("Opening matchmaking search");
        _searchCount = 0;
        ResetMatchmakingWait();

        return AppConstants.DelayMs;
    }

    private async Task<int> HandleSearchingForOpponentsAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ResetFindUnavailable();
        await RecordWaitAsync(ctx, "searching for opponents", cancellationToken)
            .ConfigureAwait(false);
        return AppConstants.DelayMs;
    }

    private async Task<int> HandleNextButtonScoutingAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ResetFindUnavailable();

        static int ReadFilter(int[] values, bool isLive, int fallback = 0) =>
            values.Length == 0 ? fallback
            : isLive && values.Length > 1 ? values[1]
            : values[0];

        var deadBaseActive = ctx.DeadBaseActive;
        var liveBaseActive = ctx.LiveBaseActive;
        long deadMinGold = ReadFilter(ctx.Config.FilterMinGold, isLive: false);
        long deadMinElixir = ReadFilter(ctx.Config.FilterMinElixir, isLive: false);
        long deadMinDark = ReadFilter(ctx.Config.FilterMinDarkElixir, isLive: false);
        var deadFilterType = ReadFilter(ctx.Config.FilterMatchType, isLive: false, FilterMatchAnd);

        long liveMinGold = ReadFilter(ctx.Config.FilterMinGold, isLive: true);
        long liveMinElixir = ReadFilter(ctx.Config.FilterMinElixir, isLive: true);
        long liveMinDark = ReadFilter(ctx.Config.FilterMinDarkElixir, isLive: true);
        var liveFilterType = ReadFilter(ctx.Config.FilterMatchType, isLive: true, FilterMatchAnd);

        var needsDark =
            (deadBaseActive && deadFilterType != FilterMatchPlus && deadMinDark > 0)
            || (liveBaseActive && liveFilterType != FilterMatchPlus && liveMinDark > 0);
        var minimumCollectors = Math.Max(1, ctx.Config.CollectorMatchesMin);

        if (_searchCount == 0 && _waitReason is null)
        {
            ctx.Logger.Info("Searching for matching base");
            ctx.Logger.Debug(
                $"filters dead=(active={deadBaseActive},type={FilterTypeName(deadFilterType)},G>={deadMinGold},E>={deadMinElixir},DE>={deadMinDark}) live=(active={liveBaseActive},type={FilterTypeName(liveFilterType)},G>={liveMinGold},E>={liveMinElixir},DE>={liveMinDark}) minCollectors={minimumCollectors} needsDark={needsDark}"
            );
        }

        var frame = ctx.Frame;
        var goldRead = Reader.ReadLoot(frame, ScreenCatalog.BattleGold, cancellationToken);
        if (!goldRead.Valid)
        {
            await RecordWaitAsync(ctx, "unreadable gold OCR", cancellationToken)
                .ConfigureAwait(false);
            return AppConstants.DelayMs;
        }

        var elixirRead = Reader.ReadLoot(frame, ScreenCatalog.BattleElixir, cancellationToken);
        if (!elixirRead.Valid)
        {
            await RecordWaitAsync(ctx, "unreadable elixir OCR", cancellationToken)
                .ConfigureAwait(false);
            return AppConstants.DelayMs;
        }

        var darkRead = needsDark
            ? Reader.ReadLoot(frame, ScreenCatalog.BattleDarkElixir, cancellationToken)
            : (Value: 0L, Valid: true);
        if (
            needsDark
            && !darkRead.Valid
            && Vision.MatchPixels(frame, ScreenCatalog.BattleHasDarkElixir)
        )
        {
            await RecordWaitAsync(ctx, "unreadable dark elixir OCR", cancellationToken)
                .ConfigureAwait(false);
            return AppConstants.DelayMs;
        }

        _searchCount++;
        var gold = goldRead.Value;
        var elixir = elixirRead.Value;
        var dark = darkRead.Value;

        var aimDeadBase =
            deadBaseActive
            && MatchesLootFilter(
                deadFilterType,
                gold,
                elixir,
                dark,
                deadMinGold,
                deadMinElixir,
                deadMinDark
            );
        var aimLiveBase =
            liveBaseActive
            && MatchesLootFilter(
                liveFilterType,
                gold,
                elixir,
                dark,
                liveMinGold,
                liveMinElixir,
                liveMinDark
            );

        var collectorStats = (Matched: 0, Filled: 0, Excluded: 0, Levels: (int?)0);
        var isDeadBase = false;
        if (aimDeadBase || aimLiveBase)
        {
            collectorStats = CountMatchingCollectors(
                ctx,
                frame,
                minimumCollectors,
                cancellationToken
            );
            isDeadBase = collectorStats.Matched >= minimumCollectors;
        }

        var collectorNote =
            aimDeadBase || aimLiveBase
                ? $" aimDead={aimDeadBase} aimLive={aimLiveBase} collectors={collectorStats.Matched}/{minimumCollectors} filled={collectorStats.Filled} excluded={collectorStats.Excluded} levels={collectorStats.Levels?.ToString(CultureInfo.InvariantCulture) ?? "skipped"}"
                : string.Empty;

        var matchDeadBase = aimDeadBase && isDeadBase;
        var matchLiveBase = aimLiveBase && !isDeadBase;
        if (matchDeadBase || matchLiveBase)
        {
            var baseLabel = matchLiveBase ? "Live Base" : "Dead Base";
            ctx.Logger.Info($"Matched {baseLabel} #{_searchCount}");
            ctx.Logger.Debug($"G={gold} E={elixir} DE={dark}{collectorNote}");
            ctx.MatchedBaseMode = matchLiveBase ? MatchMode.LiveBase : MatchMode.DeadBase;
            _baseAccepted = true;
            ResetMatchmakingWait();
            return 0;
        }

        ctx.Logger.Debug(
            $"Skipped base #{_searchCount} G={gold} E={elixir} DE={dark}{collectorNote}"
        );

        await ctx
            .Vision.ClickAsync(ScreenCatalog.NextButton, cancellationToken)
            .ConfigureAwait(false);

        ctx.RecordSkippedBase();
        ResetMatchmakingWait();
        return AppConstants.DelayMs;
    }

    private async Task RecordWaitAsync(
        WorkflowContext ctx,
        string reason,
        CancellationToken cancellationToken
    )
    {
        _waitTimer ??= Stopwatch.StartNew();
        if (!string.Equals(_waitReason, reason, StringComparison.Ordinal))
        {
            if (_waitReason is not null)
            {
                ctx.Logger.Debug(
                    $"waitState '{_waitReason}' -> '{reason}' elapsed={_waitTimer.Elapsed.TotalSeconds:0.0}s"
                );
            }

            _waitReason = reason;
        }

        var elapsedMs = _waitTimer.ElapsedMilliseconds;
        if (elapsedMs - _lastWaitLogMs >= AppConstants.TimeoutMs)
        {
            _lastWaitLogMs = elapsedMs;
            ctx.Logger.Info(
                $"Still waiting for battle screen: {reason} ({elapsedMs / 1000.0:0.0}s)"
            );
        }

        if (elapsedMs >= AppConstants.Timeout5Ms)
        {
            ResetMatchmakingWait();
            await ctx.RestartGameAsync(
                    $"Timed out waiting for Home Village battle screen state='{reason}' elapsed={elapsedMs / 1000.0:0.0}s limit={AppConstants.Timeout5Ms / 1000}s",
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    private static (int Matched, int Filled, int Excluded, int? Levels) CountMatchingCollectors(
        WorkflowContext ctx,
        ImageFrame frame,
        int minimumCollectors,
        CancellationToken cancellationToken
    )
    {
        var exclRadiusSq =
            ScreenCatalog.CollectorExclusionRadius * ScreenCatalog.CollectorExclusionRadius;
        var dupRadiusSq =
            ScreenCatalog.CollectorDuplicateRadius * ScreenCatalog.CollectorDuplicateRadius;
        var levelRadiusSq = ScreenCatalog.CollectorLevelRadius * ScreenCatalog.CollectorLevelRadius;

        var fillMatches = ctx.Vision.SearchTemplatesByPrefix(
            ScreenCatalog.ElixirCollectorFillTemplatePrefix,
            frame,
            cancellationToken,
            ScreenCatalog.CollectorSearchRegion
        );
        List<Point> filled = [];
        List<Point> exclusions = [];
        foreach (var match in fillMatches)
        {
            (
                match.Key.Contains("Exclusion", StringComparison.OrdinalIgnoreCase)
                    ? exclusions
                    : filled
            ).Add(match.Center);
        }

        var initialFilled = filled.Count;
        if (filled.Count > 0 && exclusions.Count > 0)
        {
            var kept = 0;
            for (var i = 0; i < filled.Count; i++)
            {
                var point = filled[i];
                var excluded = false;
                for (var j = 0; j < exclusions.Count; j++)
                {
                    if (WithinRadius(exclusions[j], point, exclRadiusSq))
                    {
                        excluded = true;
                        break;
                    }
                }

                if (!excluded)
                {
                    filled[kept++] = point;
                }
            }

            if (kept < filled.Count)
            {
                filled.RemoveRange(kept, filled.Count - kept);
            }
        }

        var excludedCount = initialFilled - filled.Count;
        if (filled.Count == 0)
        {
            return (0, initialFilled, excludedCount, 0);
        }

        if (filled.Count < minimumCollectors)
        {
            return (0, initialFilled, excludedCount, null);
        }

        var levels = ctx.Vision.SearchTemplatesByPrefix(
            ScreenCatalog.ElixirCollectorLevelTemplatePrefix,
            frame,
            cancellationToken,
            ScreenCatalog.CollectorSearchRegion
        );
        if (levels.Count == 0)
        {
            return (0, initialFilled, excludedCount, 0);
        }

        List<Point> centers = [];
        foreach (var collector in filled)
        {
            var duplicate = false;
            for (var i = 0; i < centers.Count; i++)
            {
                if (WithinRadius(centers[i], collector, dupRadiusSq))
                {
                    duplicate = true;
                    break;
                }
            }

            if (duplicate)
            {
                continue;
            }

            var hasLevel = false;
            for (var i = 0; i < levels.Count; i++)
            {
                if (WithinRadius(levels[i].Center, collector, levelRadiusSq))
                {
                    hasLevel = true;
                    break;
                }
            }

            if (hasLevel)
            {
                centers.Add(collector);
            }
        }

        return (centers.Count, initialFilled, excludedCount, levels.Count);
    }

    private static bool WithinRadius(Point first, Point second, int radiusSq)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        return dx * dx + dy * dy < radiusSq;
    }

    private static string FilterTypeName(int filterType) =>
        filterType switch
        {
            FilterMatchOr => "OR",
            FilterMatchPlus => "PLUS",
            _ => "AND",
        };

    private static bool MatchesLootFilter(
        int filterType,
        long gold,
        long elixir,
        long dark,
        long minGold,
        long minElixir,
        long minDark
    ) =>
        filterType switch
        {
            FilterMatchOr => (minGold > 0 && gold >= minGold)
                || (minElixir > 0 && elixir >= minElixir)
                || (minDark > 0 && dark >= minDark),
            FilterMatchPlus => minGold + minElixir > 0 && gold + elixir >= minGold + minElixir,
            _ => (minGold > 0 || minElixir > 0 || minDark > 0)
                && (minGold <= 0 || gold >= minGold)
                && (minElixir <= 0 || elixir >= minElixir)
                && (minDark <= 0 || dark >= minDark),
        };
}
