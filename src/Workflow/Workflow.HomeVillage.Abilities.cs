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
    private const int MaxHeroCheckPopupRetries = 3;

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

        var remainingPopupRetries = MaxHeroCheckPopupRetries;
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
                (heroFrame, var aborted, remainingPopupRetries) = await CaptureCleanHeroFrameAsync(
                        ctx,
                        battle,
                        remainingPopupRetries,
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
            (var slotCenter, heroFrame, var abortedLookup, remainingPopupRetries) =
                await FindHeroSlotAsync(
                        ctx,
                        battle,
                        heroKey,
                        heroFrame!,
                        remainingPopupRetries,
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
        var remainingAbilityRetries = MaxHeroCheckPopupRetries;
        var abilityActivated = false;
        var postTapElapsedMs = 0;

        for (var attempt = 0; attempt <= MaxHeroCheckPopupRetries; attempt++)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            ImageFrame? abilityFrame;
            (abilityFrame, _, remainingAbilityRetries) = await CaptureCleanHeroFrameAsync(
                    ctx,
                    battle,
                    remainingAbilityRetries,
                    logPauseOnExhaustion: false,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (abilityFrame is null || IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            (var slotCenter, abilityFrame, var abortedLookup, remainingAbilityRetries) =
                await FindHeroSlotAsync(
                        ctx,
                        battle,
                        troopKey,
                        abilityFrame!,
                        remainingAbilityRetries,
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
                $"tap=({slotCenter.Value.X},{slotCenter.Value.Y}) page={battle.AttackBar.Page} attempt={attempt + 1}/{MaxHeroCheckPopupRetries + 1}"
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

            if (remainingAbilityRetries <= 0)
            {
                break;
            }

            remainingAbilityRetries--;
            ctx.Logger.Debug(
                $"hero={troopKey} scripted ability blocked outcome={tapOutcome}; retrying"
            );
        }

        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return (true, postTapElapsedMs);
        }

        if (!abilityActivated && remainingAbilityRetries <= 0)
        {
            ctx.Logger.Warn(
                $"Gave up triggering {troopKey} scripted ability after {MaxHeroCheckPopupRetries} Battle Options interruptions"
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
        int RemainingPopupRetries
    )> FindHeroSlotAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string heroKey,
        ImageFrame frame,
        int remainingPopupRetries,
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
            return (cachedHero.Center, frame, Aborted: false, remainingPopupRetries);
        }

        var slotCenter = SearchHeroSlotCenter(ctx, heroKey, frame, cancellationToken);
        if (slotCenter is not null)
        {
            battle.Heroes.CachedSlotFallbacks.Remove(heroKey);
            return (slotCenter, frame, Aborted: false, remainingPopupRetries);
        }

        if (cachedHero is not null && cachedHero.Page != currentPage)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                return (null, null, Aborted: true, remainingPopupRetries);
            }

            await DragAttackBarAsync(ctx, battle.AttackBar, cachedHero.Page, cancellationToken)
                .ConfigureAwait(false);

            (var draggedFrame, var abortedAfterDrag, remainingPopupRetries) =
                await CaptureCleanHeroFrameAsync(
                        ctx,
                        battle,
                        remainingPopupRetries,
                        logPauseOnExhaustion,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            if (draggedFrame is null)
            {
                return (null, null, Aborted: abortedAfterDrag, remainingPopupRetries);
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

        return (slotCenter, frame, Aborted: false, remainingPopupRetries);
    }

    private async Task<(
        ImageFrame? Frame,
        bool Aborted,
        int RemainingPopupRetries
    )> CaptureCleanHeroFrameAsync(
        WorkflowContext ctx,
        BattleSession battle,
        int remainingPopupRetries,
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
                    return (null, true, remainingPopupRetries);
                }

                battle.Heroes.LastHealthCheckTimestamp = Stopwatch.GetTimestamp();
                return (captured, false, remainingPopupRetries);
            }

            if (
                optionsResult.Outcome == BattleOptionsOutcome.Final
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return (null, true, remainingPopupRetries);
            }

            if (optionsResult.Outcome != BattleOptionsOutcome.MidBattle)
            {
                return (null, false, remainingPopupRetries);
            }

            if (remainingPopupRetries <= 0)
            {
                if (logPauseOnExhaustion)
                {
                    ctx.Logger.Warn(
                        $"Paused hero health checks after {MaxHeroCheckPopupRetries} Battle Options interruptions"
                    );
                }
                return (null, false, remainingPopupRetries);
            }

            remainingPopupRetries--;
        }
    }

    private async Task<bool> VerifyHeroDeployedAfterPopupAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        int heroIndex,
        Point preferredSlotCenter,
        ImageFrame? cleanPage0Frame,
        CancellationToken cancellationToken
    )
    {
        var attackBar = battle.AttackBar;
        var verifyCleanFrame = cleanPage0Frame;
        for (var verifyAttempt = 0; verifyAttempt < MaxDropPopupRetries; verifyAttempt++)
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
                    continue;
                }
                if (verifyOptions.Outcome != BattleOptionsOutcome.None)
                {
                    break;
                }
            }

            var heroX = SearchHeroSlotCenter(ctx, troopKey, verifyFrame, cancellationToken)?.X
                ?? verifySlot.Center.X;
            return ScreenCatalog.HeroHealthIsGreen(verifyFrame, heroIndex, heroX);
        }

        return false;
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
