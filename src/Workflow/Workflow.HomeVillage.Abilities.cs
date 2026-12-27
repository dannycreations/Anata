using System.Diagnostics;
using System.Drawing;
using Anata.Android;
using Anata.Catalog;
using Anata.Core;
using Anata.Csv;

namespace Anata.Workflow;

internal sealed partial class HomeVillageWorkflow
{
    private const int WardenSuppressThresholdMs = 1000;
    private const int HeroMidDropCheckThrottleMs = 250;
    private const int HeroAbilityPostTapDelayMs = 300;
    private const int PopupRetryTimeoutMs = 30_000;

    private sealed class HeroAbilityState
    {
        public CsvHeroDeployment Tracker { get; } = new();
        public Dictionary<string, DeploymentSlot> DroppedSlots { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public HashSet<int> MissingSlotLogged { get; } = [];
        public Dictionary<
            string,
            (Point Center, int Page, int PopupCount)
        > CachedSlotFallbacks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public long? LastHealthCheckTimestamp { get; set; }
        public bool SuppressWardenCheck { get; set; }
    }

    private static (bool CanRetry, long? PopupStartedAt) CheckPopupRetry(long? popupStartedAt)
    {
        if (popupStartedAt is not { } startedAt)
        {
            return (true, Stopwatch.GetTimestamp());
        }

        return (
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds < PopupRetryTimeoutMs,
            startedAt
        );
    }

    private static bool HasPopupRetryTimedOut(long? popupStartedAt) =>
        popupStartedAt is { } startedAt
        && Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds >= PopupRetryTimeoutMs;

    private async Task<bool> CheckDueHeroesAsync(
        WorkflowContext ctx,
        BattleSession battle,
        bool suppressWarden,
        int minIntervalMs,
        ImageFrame? providedFrame,
        CancellationToken cancellationToken
    )
    {
        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return true;
        }

        var heroes = battle.Heroes;
        if (
            !heroes.Tracker.AnyDue(suppressWarden)
            || (
                minIntervalMs > 0
                && heroes.LastHealthCheckTimestamp is { } lastCheck
                && Stopwatch.GetElapsedTime(lastCheck).TotalMilliseconds < minIntervalMs
            )
        )
        {
            return false;
        }

        long? popupStartedAt = null;
        var anyIntercepted = false;
        var heroFrame = providedFrame;

        if (heroFrame is not null)
        {
            heroes.LastHealthCheckTimestamp = Stopwatch.GetTimestamp();
        }

        foreach (var heroIndex in CsvHeroDeployment.CheckOrder)
        {
            if (suppressWarden && heroIndex == CsvHeroDeployment.WardenIndex)
            {
                continue;
            }

            if (!heroes.Tracker.NeedsCheck(heroIndex))
            {
                continue;
            }

            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                return true;
            }

            if (heroFrame is null)
            {
                (heroFrame, var aborted, popupStartedAt) = await CaptureCleanHeroFrameAsync(
                        ctx,
                        battle,
                        popupStartedAt,
                        logPauseOnExhaustion: true,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (heroFrame is null)
                {
                    return aborted;
                }
            }

            var heroKey = CsvHeroDeployment.Names[heroIndex];
            (var slotCenter, heroFrame, var abortedLookup, popupStartedAt) =
                await FindHeroSlotAsync(
                        ctx,
                        battle,
                        heroKey,
                        heroFrame!,
                        popupStartedAt,
                        logPauseOnExhaustion: true,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            if (heroFrame is null)
            {
                return abortedLookup;
            }

            if (slotCenter is null)
            {
                if (heroes.MissingSlotLogged.Add(heroIndex))
                {
                    ctx.Logger.Debug($"hero={heroKey} slot=not_found action=skip_health_check");
                }
                continue;
            }

            if (ScreenCatalog.HeroHealthIsGreen(heroFrame, heroIndex, slotCenter.Value.X))
            {
                continue;
            }

            ctx.Logger.Info($"Triggering {heroKey} ability (low health)");
            ctx.Logger.Debug(
                $"tap=({slotCenter.Value.X},{slotCenter.Value.Y}) page={battle.AttackBar.Page}"
            );
            var (tapOutcome, postFrame, _) = await TapHeroAbilityAndConfirmAsync(
                    ctx,
                    battle,
                    heroIndex,
                    slotCenter.Value,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (tapOutcome is null)
            {
                heroFrame = null;
                continue;
            }

            var tapAborted = IsBattleAborted(ctx, battle, cancellationToken);
            if (
                tapOutcome is BattleOptionsOutcome.Final or BattleOptionsOutcome.Unresolved
                || tapAborted
            )
            {
                return tapAborted;
            }

            if (tapOutcome != BattleOptionsOutcome.None)
            {
                ctx.Logger.Debug(
                    $"hero={heroKey} outcome={tapOutcome}; keeping health check armed"
                );
                anyIntercepted = true;
                heroFrame = null;
                continue;
            }

            heroFrame = postFrame!;
            if (Vision.MatchPixels(heroFrame, ScreenCatalog.EndBattleScene))
            {
                battle.EndBattleFrame = heroFrame;
                return true;
            }
        }

        if (!anyIntercepted)
        {
            heroes.LastHealthCheckTimestamp = Stopwatch.GetTimestamp();
        }

        return IsBattleAborted(ctx, battle, cancellationToken);
    }

    private async Task<(bool Aborted, int PostTapElapsedMs)> TryTriggerScriptedHeroAbilityAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        int heroIndex,
        CancellationToken cancellationToken
    )
    {
        var heroes = battle.Heroes;
        long? popupStartedAt = null;
        var abilityActivated = false;
        var postTapElapsedMs = 0;

        while (true)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            ImageFrame? abilityFrame;
            (abilityFrame, _, popupStartedAt) = await CaptureCleanHeroFrameAsync(
                    ctx,
                    battle,
                    popupStartedAt,
                    logPauseOnExhaustion: false,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (abilityFrame is null || IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            (var slotCenter, abilityFrame, var abortedLookup, popupStartedAt) =
                await FindHeroSlotAsync(
                        ctx,
                        battle,
                        troopKey,
                        abilityFrame!,
                        popupStartedAt,
                        logPauseOnExhaustion: false,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            if (abortedLookup || abilityFrame is null)
            {
                break;
            }

            if (slotCenter is null)
            {
                ctx.Logger.Debug($"hero={troopKey} slot=not_found action=skip_scripted_ability");
                break;
            }

            ctx.Logger.Info($"Triggering {troopKey} ability (script)");
            ctx.Logger.Debug(
                $"tap=({slotCenter.Value.X},{slotCenter.Value.Y}) page={battle.AttackBar.Page}"
            );
            var (tapOutcome, _, elapsedMs) = await TapHeroAbilityAndConfirmAsync(
                    ctx,
                    battle,
                    heroIndex,
                    slotCenter.Value,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (tapOutcome is null or BattleOptionsOutcome.None)
            {
                postTapElapsedMs = elapsedMs;
                abilityActivated = true;
                break;
            }

            if (
                tapOutcome is BattleOptionsOutcome.Final or BattleOptionsOutcome.Unresolved
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                break;
            }

            bool canRetry;
            (canRetry, popupStartedAt) = CheckPopupRetry(popupStartedAt);
            if (!canRetry)
            {
                break;
            }

            var popupElapsedMs = (int)
                Stopwatch.GetElapsedTime(popupStartedAt!.Value).TotalMilliseconds;
            ctx.Logger.Debug(
                $"hero={troopKey} scripted ability blocked outcome={tapOutcome} elapsedMs={popupElapsedMs} limitMs={PopupRetryTimeoutMs}; retrying"
            );
        }

        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return (true, postTapElapsedMs);
        }

        if (!abilityActivated && HasPopupRetryTimedOut(popupStartedAt))
        {
            ctx.Logger.Warn(
                $"Gave up triggering {troopKey} scripted ability after {PopupRetryTimeoutMs / 1000}s of Battle Options interruptions"
            );
        }

        if (heroIndex == CsvHeroDeployment.WardenIndex)
        {
            heroes.SuppressWardenCheck = false;
        }

        return (false, postTapElapsedMs);
    }

    private async Task<(
        BattleOptionsOutcome? Outcome,
        ImageFrame? PostFrame,
        int PostTapElapsedMs
    )> TapHeroAbilityAndConfirmAsync(
        WorkflowContext ctx,
        BattleSession battle,
        int heroIndex,
        Point slotCenter,
        CancellationToken cancellationToken
    )
    {
        await ctx
            .Device.TapAsync(
                slotCenter.X,
                slotCenter.Y,
                AndroidConstants.DefaultTapDelayMs,
                cancellationToken
            )
            .ConfigureAwait(false);
        battle.AttackBar.ClearSelection();
        var postTapTimer = Stopwatch.StartNew();
        await Vision.DelayAsync(HeroAbilityPostTapDelayMs, cancellationToken).ConfigureAwait(false);

        if (!ctx.Config.BattleOptionsMonitoring)
        {
            battle.Heroes.Tracker.ClearCheck(heroIndex);
            return (null, null, (int)postTapTimer.ElapsedMilliseconds);
        }

        var postFrame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var postOptions = await _battleOptions
            .HandleCurrentFrameAsync(ctx, postFrame, forceCheck: true, cancellationToken)
            .ConfigureAwait(false);
        if (postOptions.Outcome != BattleOptionsOutcome.None)
        {
            return (postOptions.Outcome, null, 0);
        }

        battle.Heroes.LastHealthCheckTimestamp = Stopwatch.GetTimestamp();
        battle.Heroes.Tracker.ClearCheck(heroIndex);
        return (BattleOptionsOutcome.None, postFrame, (int)postTapTimer.ElapsedMilliseconds);
    }

    private async Task<(
        Point? SlotCenter,
        ImageFrame? Frame,
        bool Aborted,
        long? PopupStartedAt
    )> FindHeroSlotAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string heroKey,
        ImageFrame frame,
        long? popupStartedAt,
        bool logPauseOnExhaustion,
        CancellationToken cancellationToken
    )
    {
        var cachedHero = FindCachedHeroSlot(battle, heroKey);
        var currentPage = battle.AttackBar.Page;
        var popupCount = battle.BattleOptions.MidBattleHandledCount;
        if (
            cachedHero is not null
            && cachedHero.Page == currentPage
            && battle.Heroes.CachedSlotFallbacks.TryGetValue(heroKey, out var cachedFallback)
            && cachedFallback == (cachedHero.Center, currentPage, popupCount)
        )
        {
            return (cachedHero.Center, frame, Aborted: false, popupStartedAt);
        }

        var slotCenter = SearchHeroSlotCenter(ctx, heroKey, frame, cancellationToken);
        if (slotCenter is not null)
        {
            battle.Heroes.CachedSlotFallbacks.Remove(heroKey);
            return (slotCenter, frame, Aborted: false, popupStartedAt);
        }

        if (cachedHero is not null && cachedHero.Page != currentPage)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                return (null, null, Aborted: true, popupStartedAt);
            }

            await DragAttackBarAsync(ctx, battle.AttackBar, cachedHero.Page, cancellationToken)
                .ConfigureAwait(false);

            (var draggedFrame, var abortedAfterDrag, popupStartedAt) =
                await CaptureCleanHeroFrameAsync(
                        ctx,
                        battle,
                        popupStartedAt,
                        logPauseOnExhaustion,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            if (draggedFrame is null)
            {
                return (null, null, Aborted: abortedAfterDrag, popupStartedAt);
            }

            frame = draggedFrame;
            currentPage = battle.AttackBar.Page;
            var updatedPopupCount = battle.BattleOptions.MidBattleHandledCount;
            if (updatedPopupCount != popupCount)
            {
                cachedHero = FindCachedHeroSlot(battle, heroKey);
                popupCount = updatedPopupCount;
            }

            slotCenter = SearchHeroSlotCenter(ctx, heroKey, frame, cancellationToken);
            if (slotCenter is not null)
            {
                battle.Heroes.CachedSlotFallbacks.Remove(heroKey);
            }
        }

        if (slotCenter is null && cachedHero is not null && cachedHero.Page == currentPage)
        {
            slotCenter = cachedHero.Center;
            var entry = (slotCenter.Value, currentPage, popupCount);
            if (
                !battle.Heroes.CachedSlotFallbacks.TryGetValue(heroKey, out var previous)
                || previous != entry
            )
            {
                battle.Heroes.CachedSlotFallbacks[heroKey] = entry;
                ctx.Logger.Debug(
                    $"hero={heroKey} usingCachedSlot=({slotCenter.Value.X},{slotCenter.Value.Y}) page={currentPage}"
                );
            }
        }

        return (slotCenter, frame, Aborted: false, popupStartedAt);
    }

    private async Task<(
        ImageFrame? Frame,
        bool Aborted,
        long? PopupStartedAt
    )> CaptureCleanHeroFrameAsync(
        WorkflowContext ctx,
        BattleSession battle,
        long? popupStartedAt,
        bool logPauseOnExhaustion,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            var captured = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var optionsResult = await _battleOptions
                .HandleCurrentFrameAsync(ctx, captured, forceCheck: true, cancellationToken)
                .ConfigureAwait(false);
            if (optionsResult.Outcome == BattleOptionsOutcome.None)
            {
                if (Vision.MatchPixels(captured, ScreenCatalog.EndBattleScene))
                {
                    battle.EndBattleFrame = captured;
                    return (null, true, popupStartedAt);
                }

                battle.Heroes.LastHealthCheckTimestamp = Stopwatch.GetTimestamp();
                return (captured, false, popupStartedAt);
            }

            if (
                optionsResult.Outcome == BattleOptionsOutcome.Final
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return (null, true, popupStartedAt);
            }

            if (optionsResult.Outcome != BattleOptionsOutcome.MidBattle)
            {
                return (null, false, popupStartedAt);
            }

            bool canRetry;
            (canRetry, popupStartedAt) = CheckPopupRetry(popupStartedAt);
            if (!canRetry)
            {
                if (logPauseOnExhaustion)
                {
                    ctx.Logger.Warn(
                        $"Paused hero health checks after {PopupRetryTimeoutMs / 1000}s of Battle Options interruptions"
                    );
                }
                return (null, false, popupStartedAt);
            }
        }
    }

    private async Task<(bool Deployed, long? PopupStartedAt)> VerifyHeroDeployedAfterPopupAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        int heroIndex,
        Point preferredSlotCenter,
        ImageFrame? cleanPage0Frame,
        long? popupStartedAt,
        CancellationToken cancellationToken
    )
    {
        var attackBar = battle.AttackBar;
        var verifyCleanFrame = cleanPage0Frame;
        while (true)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            var verifyIndex = FindDeploymentSlotIndex(
                attackBar.Slots,
                troopKey,
                preferredSlotCenter
            );
            if (verifyIndex < 0)
            {
                break;
            }

            var verifySlot = attackBar.Slots[verifyIndex];
            ImageFrame verifyFrame;
            if (verifyCleanFrame is not null && verifySlot.Page == 0 && attackBar.Page == 0)
            {
                verifyFrame = verifyCleanFrame;
                verifyCleanFrame = null;
            }
            else
            {
                verifyCleanFrame = null;
                if (attackBar.Page != verifySlot.Page)
                {
                    await DragAttackBarAsync(ctx, attackBar, verifySlot.Page, cancellationToken)
                        .ConfigureAwait(false);
                }

                verifyFrame = await ctx
                    .Vision.CaptureAsync(cancellationToken)
                    .ConfigureAwait(false);
                var verifyOptions = await _battleOptions
                    .HandleCurrentFrameAsync(ctx, verifyFrame, forceCheck: true, cancellationToken)
                    .ConfigureAwait(false);
                if (verifyOptions.Outcome == BattleOptionsOutcome.MidBattle)
                {
                    bool canRetry;
                    (canRetry, popupStartedAt) = CheckPopupRetry(popupStartedAt);
                    if (!canRetry)
                    {
                        break;
                    }
                    continue;
                }
                if (verifyOptions.Outcome != BattleOptionsOutcome.None)
                {
                    break;
                }
            }

            var heroX = SearchHeroSlotCenter(ctx, troopKey, verifyFrame, cancellationToken)?.X
                ?? verifySlot.Center.X;
            return (ScreenCatalog.HeroHealthIsGreen(verifyFrame, heroIndex, heroX), popupStartedAt);
        }

        return (false, popupStartedAt);
    }

    private static Point? SearchHeroSlotCenter(
        WorkflowContext ctx,
        string heroKey,
        ImageFrame frame,
        CancellationToken cancellationToken
    )
    {
        var heroDetector = AttackBarCatalog.Lookup(heroKey);
        return heroDetector is { Kind: TroopKind.Hero }
            ? ctx
                .Vision.SearchBest(
                    heroDetector.TemplateSpecs,
                    frame,
                    cancellationToken,
                    ScreenCatalog.AttackBarRegion
                )
                ?.Center
            : null;
    }

    private static DeploymentSlot? FindCachedHeroSlot(BattleSession battle, string heroKey)
    {
        DeploymentSlot? cachedHero = null;
        for (var i = 0; i < battle.AttackBar.Slots.Count; i++)
        {
            if (
                string.Equals(
                    battle.AttackBar.Slots[i].TroopKey,
                    heroKey,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                cachedHero = battle.AttackBar.Slots[i];
                if (cachedHero.Quantity > 0)
                {
                    break;
                }
            }
        }

        return cachedHero ?? battle.Heroes.DroppedSlots.GetValueOrDefault(heroKey);
    }
}
