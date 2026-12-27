using System.Diagnostics;
using System.Drawing;
using Anata.Android;
using Anata.Catalog;
using Anata.Core;
using Anata.Csv;

namespace Anata.Workflow;

internal sealed partial class HomeVillageWorkflow
{
    private const int HeroSelectSettleMs = 300;
    private const int SpecialSlotSelectSettleMs = 100;
    private const int SlotSelectSettleMs = 100;
    private const int RemainSlotSleepMs = 250;
    private const int LiveQuantityCheckIntervalTaps = 10;
    private const int MissingLiveSlotTimeoutMs = 3_000;
    private const string FallbackRemainVectorLabel = "FALLBACK";

    private enum LiveSyncOutcome
    {
        Continue,
        RetryTap,
        Exhausted,
        Aborted,
    }

    private enum PreTapOutcome
    {
        Ready,
        Retry,
        Stop,
        Abort,
    }

    internal readonly record struct DropTarget(
        string Label,
        int Index,
        Point Point,
        int Quantity,
        int? ChangePointDelayMs
    );

    private readonly record struct TapPointSource(
        DropTarget Target,
        string TroopKey,
        string LogPrefix,
        int RangeX,
        int RangeY,
        Point FixedPoint,
        bool HasRandom
    )
    {
        public static TapPointSource Create(
            Logger logger,
            BattleSession battle,
            DropTarget target,
            string troopKey,
            string logPrefix = ""
        )
        {
            var (rangeX, rangeY) = GetRandomRanges(battle.Script.Points, target.Label);
            if (rangeX != 0 || rangeY != 0)
            {
                return new TapPointSource(
                    target,
                    troopKey,
                    logPrefix,
                    rangeX,
                    rangeY,
                    default,
                    HasRandom: true
                );
            }

            var fixedPoint = DropGeometry.HomeVillageEdges.ClampInside(target.Point);
            var details = new DropPointDetails(target.Point, Point.Empty, fixedPoint);
            logger.Debug(
                $"{logPrefix}troop={troopKey} qty={target.Quantity} vector={target.Label}[{target.Index}] {DropGeometry.FormatTapCoordinates(in details)}"
            );
            return new TapPointSource(
                target,
                troopKey,
                logPrefix,
                0,
                0,
                fixedPoint,
                HasRandom: false
            );
        }

        public Point Next(Logger logger, int tap, int tapCount)
        {
            if (!HasRandom)
            {
                return FixedPoint;
            }

            var details = DropGeometry.HomeVillageEdges.ApplyRandomAndClampDetailed(
                Target.Point.X,
                Target.Point.Y,
                Random.Shared,
                RangeX,
                RangeY
            );
            logger.Debug(
                $"{LogPrefix}troop={TroopKey} tap={tap + 1}/{tapCount} vector={Target.Label}[{Target.Index}] {DropGeometry.FormatTapCoordinates(in details)}"
            );
            return details.Clamp;
        }
    }

    private sealed class WaitStepState(
        CsvWaitBreakConditions conditions,
        int durationMs,
        bool needsDamage,
        bool needsFramePolling,
        long pausedBaselineMs
    )
    {
        public CsvWaitBreakConditions Conditions { get; } = conditions;
        public int DurationMs { get; } = durationMs;
        public bool NeedsDamage { get; } = needsDamage;
        public bool NeedsFramePolling { get; } = needsFramePolling;
        public Stopwatch Timer { get; } = Stopwatch.StartNew();
        public long PausedBaselineMs { get; } = pausedBaselineMs;
        public long CachedDamage { get; set; }
        public long LastExpensiveCheckMs { get; set; } = -BattleOptionsHandler.CheckThrottleMs;
    }

    private async Task<int> ExecuteScriptStepsAsync(
        WorkflowContext ctx,
        BattleSession battle,
        bool entryFrameFresh,
        CancellationToken cancellationToken
    )
    {
        while (
            battle.StepIndex < battle.Script.Steps.Count
            && !IsBattleAborted(ctx, battle, cancellationToken)
        )
        {
            if (
                battle.ActiveWait is null
                && await CheckDueHeroesAsync(
                        ctx,
                        battle,
                        suppressWarden: battle.Heroes.SuppressWardenCheck,
                        minIntervalMs: 0,
                        providedFrame: entryFrameFresh ? ctx.Frame : null,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return 0;
            }

            var step = battle.Script.Steps[battle.StepIndex];
            switch (step)
            {
                case CsvRecalcStep:
                    ctx.Logger.Info("Recalculating attack bar (RECALC)");
                    await RefreshAttackBarIfNeededAsync(
                            ctx,
                            battle,
                            suppressWarden: battle.Heroes.SuppressWardenCheck,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    entryFrameFresh = false;
                    if (!IsBattleAborted(ctx, battle, cancellationToken))
                    {
                        battle.StepIndex++;
                    }
                    break;
                case CsvWaitStep waitStep:
                    if (battle.ActiveWait is null)
                    {
                        battle.ActiveWait = CreateWaitStepState(ctx, battle, waitStep);
                        if (battle.ActiveWait is null)
                        {
                            battle.StepIndex++;
                            continue;
                        }
                    }

                    if (!battle.ActiveWait.NeedsFramePolling)
                    {
                        var waitDurationMs = battle.ActiveWait.DurationMs;
                        await SleepGuardedAsync(
                                ctx,
                                battle,
                                waitDurationMs,
                                suppressWarden: false,
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                        battle.ActiveWait = null;
                        entryFrameFresh = false;
                        if (!IsBattleAborted(ctx, battle, cancellationToken))
                        {
                            battle.StepIndex++;
                        }
                        continue;
                    }

                    // Yield once for a fresh frame so WorkflowEngine runs Fatal/Network/
                    // BattleOptions/EndBattle checks before evaluating visual WAIT conditions.
                    if (!entryFrameFresh)
                    {
                        return 0;
                    }

                    var waitDelayMs = await ExecuteWaitStepTickAsync(ctx, battle, cancellationToken)
                        .ConfigureAwait(false);
                    if (
                        battle.ActiveWait is not null
                        || IsBattleAborted(ctx, battle, cancellationToken)
                    )
                    {
                        return waitDelayMs;
                    }

                    entryFrameFresh = false;
                    break;
                case CsvDropStep dropStep:
                    var performedWork = await ExecuteDropStepAsync(
                            ctx,
                            battle,
                            dropStep,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    if (performedWork)
                    {
                        entryFrameFresh = false;
                    }
                    if (!IsBattleAborted(ctx, battle, cancellationToken))
                    {
                        battle.StepIndex++;
                    }
                    break;
                default:
                    battle.StepIndex++;
                    break;
            }
        }

        if (
            battle.StepIndex >= battle.Script.Steps.Count
            && !battle.FinishedRemainingCheck
            && !IsBattleAborted(ctx, battle, cancellationToken)
        )
        {
            await FinishDeploymentAsync(
                    ctx,
                    battle,
                    providedFrame: entryFrameFresh ? ctx.Frame : null,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        return 0;
    }

    private async Task FinishDeploymentAsync(
        WorkflowContext ctx,
        BattleSession battle,
        ImageFrame? providedFrame,
        CancellationToken cancellationToken
    )
    {
        await CheckDueHeroesAsync(
                ctx,
                battle,
                suppressWarden: false,
                minIntervalMs: 0,
                providedFrame: providedFrame,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (
            !IsBattleAborted(ctx, battle, cancellationToken)
            && battle.BattleOptions.MidBattleHandledCount > battle.RemainHandledCount
        )
        {
            await DeployRemainingAsync(
                    ctx,
                    battle,
                    battle.RemainAction,
                    battle.RemainDropVectors,
                    barJustRefreshed: battle.BattleOptions.LastHandledAtRefresh
                        == battle.BattleOptions.MidBattleHandledCount,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        battle.FinishedRemainingCheck = true;
        battle.AttackBar.ClearSelection();
        ctx.Logger.Info("Finished deploying troops");
    }

    private async Task<bool> RefreshAttackBarIfNeededAsync(
        WorkflowContext ctx,
        BattleSession battle,
        bool suppressWarden,
        CancellationToken cancellationToken
    )
    {
        var handledBefore = battle.BattleOptions.MidBattleHandledCount;
        var hasDueHeroes = battle.Heroes.Tracker.AnyDue(suppressWarden);
        ImageFrame? capturedFrame = null;
        if (ctx.Config.BattleOptionsMonitoring)
        {
            // Capture once so popup handling, EndBattleScene detection, due hero checks,
            // and a clean page-0 bar scan can share the same frame instead of re-capturing.
            capturedFrame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var optionsResult = await _battleOptions
                .HandleCurrentFrameAsync(ctx, capturedFrame, forceCheck: true, cancellationToken)
                .ConfigureAwait(false);
            if (
                optionsResult.Outcome
                    is BattleOptionsOutcome.Final
                        or BattleOptionsOutcome.Unresolved
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return true;
            }

            if (optionsResult.Outcome == BattleOptionsOutcome.None)
            {
                if (Vision.MatchPixels(capturedFrame, ScreenCatalog.EndBattleScene))
                {
                    battle.EndBattleFrame = capturedFrame;
                    return true;
                }
            }
            else
            {
                capturedFrame = null;
            }
        }

        if (
            await CheckDueHeroesAsync(
                    ctx,
                    battle,
                    suppressWarden,
                    minIntervalMs: 0,
                    providedFrame: capturedFrame,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return true;
        }

        if (battle.BattleOptions.MidBattleHandledCount == handledBefore)
        {
            var (refreshed, valid) = await ScanAttackBarWithPopupsAsync(
                    ctx,
                    battle,
                    isInitialScan: false,
                    previousBar: battle.AttackBar.Slots,
                    initialPage0Frame: hasDueHeroes ? null : capturedFrame,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (valid)
            {
                battle.AttackBar.Slots.Clear();
                battle.AttackBar.Slots.AddRange(refreshed);
            }
            else if (!IsBattleAborted(ctx, battle, cancellationToken))
            {
                ctx.Logger.Warn("Attack bar refresh failed; keeping previous bar snapshot");
            }
        }

        return false;
    }

    private static WaitStepState? CreateWaitStepState(
        WorkflowContext ctx,
        BattleSession battle,
        CsvWaitStep waitStep
    )
    {
        var conditions = waitStep.Wait.Breaks.Resolve(
            battle.Heroes.Tracker,
            battle.AttackBar.DroppedSiegeSlot is not null
        );
        var waitDurationMs =
            waitStep.Wait.MinMs >= waitStep.Wait.MaxMs
                ? waitStep.Wait.MinMs
                : Random.Shared.Next(waitStep.Wait.MinMs, waitStep.Wait.MaxMs + 1);
        if (waitDurationMs >= 1000 && !conditions.BreakImmediately)
        {
            ctx.Logger.Info($"Waiting up to {waitDurationMs / 1000.0:0.0}s");
        }
        ctx.Logger.Debug($"waitMs={waitDurationMs} breaks=[{conditions}]");
        if (conditions.BreakImmediately)
        {
            return null;
        }

        var needsDamage =
            conditions.BreakOnTownHall
            || conditions.BreakOnTownHallAndSiege
            || conditions.BreakOnFiftyPercent
            || ctx.Config.StopAtkPctHigherEnable;
        var needsFramePolling =
            needsDamage
            || conditions.BreakOnSiege
            || conditions.BreakOnQueenAndKingActivation
            || conditions.HeroActivationMask != 0
            || ctx.Config.StopAtkNoResources
            || ctx.Config.StopAtkOneStar
            || ctx.Config.StopAtkTwoStars;
        return new WaitStepState(
            conditions,
            waitDurationMs,
            needsDamage,
            needsFramePolling,
            battle.BattleOptions.PausedMs
        );
    }

    private async Task<int> ExecuteWaitStepTickAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CancellationToken cancellationToken
    )
    {
        var wait = battle.ActiveWait!;
        var elapsedMs = WorkflowEngine.GetPauseAdjustedElapsedMs(
            wait.Timer,
            wait.PausedBaselineMs,
            battle.BattleOptions.PausedMs
        );
        if (elapsedMs >= wait.DurationMs)
        {
            battle.ActiveWait = null;
            battle.StepIndex++;
            return 0;
        }

        var expensiveDue =
            elapsedMs - wait.LastExpensiveCheckMs >= BattleOptionsHandler.CheckThrottleMs;
        if (expensiveDue)
        {
            wait.LastExpensiveCheckMs = elapsedMs;
        }

        var waitFrame = ctx.Frame;
        await WorkflowEngine
            .TryActivateBattleSpeedAsync(
                ctx,
                battle.Phase,
                waitFrame,
                cancellationToken,
                requireBattleTimerStarted: true
            )
            .ConfigureAwait(false);

        var handledBeforeHeroCheck = battle.BattleOptions.MidBattleHandledCount;
        if (
            await CheckDueHeroesAsync(
                    ctx,
                    battle,
                    suppressWarden: false,
                    minIntervalMs: 0,
                    waitFrame,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            battle.ActiveWait = null;
            return 0;
        }

        if (wait.Conditions.IsActivationTriggered(battle.Heroes.Tracker))
        {
            ctx.Logger.Debug("Breaking WAIT: watched hero ability fired");
            battle.ActiveWait = null;
            battle.StepIndex++;
            return 0;
        }

        if (battle.BattleOptions.MidBattleHandledCount > handledBeforeHeroCheck)
        {
            return 0;
        }

        bool? battleStar1Cache = null;
        bool? battleStar2Cache = null;
        bool HasOneStar() =>
            battleStar1Cache ??= Vision.MatchPixels(waitFrame, ScreenCatalog.BattleStar1);
        bool HasTwoStars() =>
            battleStar2Cache ??= Vision.MatchPixels(waitFrame, ScreenCatalog.BattleStar2);

        var rawDamageText =
            wait.NeedsDamage && expensiveDue
                ? Reader.ReadDamageText(waitFrame, cancellationToken)
                : null;
        if (!string.IsNullOrEmpty(rawDamageText))
        {
            wait.CachedDamage = OcrNumericText.ParseDamage(rawDamageText);
        }
        var damage = wait.CachedDamage;

        var siegeDestroyed = false;
        if (
            (wait.Conditions.BreakOnSiege || wait.Conditions.BreakOnTownHallAndSiege)
            && battle.AttackBar.DroppedSiegeSlot is { } siegeSlot
        )
        {
            var siegeFrame = waitFrame;
            var siegeFrameReady = true;
            if (battle.AttackBar.Page != siegeSlot.Page)
            {
                await DragAttackBarAsync(ctx, battle.AttackBar, siegeSlot.Page, cancellationToken)
                    .ConfigureAwait(false);
                siegeFrame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
                var postDragOptions = await _battleOptions
                    .HandleCurrentFrameAsync(ctx, siegeFrame, forceCheck: true, cancellationToken)
                    .ConfigureAwait(false);
                if (IsBattleAborted(ctx, battle, cancellationToken))
                {
                    battle.ActiveWait = null;
                    return 0;
                }

                if (postDragOptions.Outcome == BattleOptionsOutcome.MidBattle)
                {
                    return 0;
                }

                if (postDragOptions.Outcome != BattleOptionsOutcome.None)
                {
                    siegeFrameReady = false;
                }
            }

            if (siegeFrameReady && battle.AttackBar.DroppedSiegeSlot is { } currentSiege)
            {
                siegeDestroyed = ScreenCatalog.SiegeIsDestroyed(siegeFrame, currentSiege.Center);
                if (siegeDestroyed)
                {
                    ctx.Logger.Debug(
                        $"siege=({currentSiege.Center.X},{currentSiege.Center.Y}) page={currentSiege.Page} destroyed=true elapsedMs={elapsedMs}"
                    );
                    if (wait.Conditions.BreakOnSiege)
                    {
                        battle.ActiveWait = null;
                        battle.StepIndex++;
                        return 0;
                    }
                }
            }
        }

        var townHallDestroyed = false;
        if (wait.Conditions.BreakOnTownHall || wait.Conditions.BreakOnTownHallAndSiege)
        {
            var battleStar1 = HasOneStar();
            var battleStar2 = HasTwoStars();

            if ((battleStar1 && damage < 50) || battleStar2)
            {
                townHallDestroyed = true;
            }

            if (townHallDestroyed)
            {
                ctx.Logger.Debug(
                    $"townHallDestroyed=true elapsedMs={elapsedMs} damage={damage}% damageOcr='{rawDamageText}' won1={battleStar1} won2={battleStar2}"
                );
            }
        }

        if (
            (wait.Conditions.BreakOnTownHall && townHallDestroyed)
            || (wait.Conditions.BreakOnTownHallAndSiege && siegeDestroyed && townHallDestroyed)
        )
        {
            battle.ActiveWait = null;
            battle.StepIndex++;
            return 0;
        }

        if (wait.Conditions.BreakOnFiftyPercent && damage > 49)
        {
            ctx.Logger.Debug($"Breaking WAIT: damage={damage}% damageOcr='{rawDamageText}' (>49%)");
            battle.ActiveWait = null;
            battle.StepIndex++;
            return 0;
        }

        if (ctx.Config.StopAtkNoResources && expensiveDue)
        {
            var battleGold = Reader.ReadLoot(
                waitFrame,
                ScreenCatalog.BattleGold,
                cancellationToken
            );
            if (battleGold.Valid && battleGold.Value == 0)
            {
                var battleElixir = Reader.ReadLoot(
                    waitFrame,
                    ScreenCatalog.BattleElixir,
                    cancellationToken
                );
                if (battleElixir.Valid && battleElixir.Value == 0)
                {
                    var battleDark = Reader.ReadLoot(
                        waitFrame,
                        ScreenCatalog.BattleDarkElixir,
                        cancellationToken
                    );
                    var darkDepleted = battleDark.Valid
                        ? battleDark.Value == 0
                        : !Vision.MatchPixels(waitFrame, ScreenCatalog.BattleHasDarkElixir);
                    if (darkDepleted)
                    {
                        return RequestEarlyEnd(
                            ctx,
                            battle,
                            "All enemy resources depleted; stopping deployment"
                        );
                    }
                }
            }
        }

        var stopReason =
            ctx.Config.StopAtkTwoStars && HasTwoStars() ? "2 stars reached"
            : ctx.Config.StopAtkOneStar && HasOneStar() ? "1 star reached"
            : ctx.Config.StopAtkPctHigherEnable && damage > ctx.Config.StopAtkPctHigherAmt
                ? $"damage>{ctx.Config.StopAtkPctHigherAmt}%"
            : null;
        if (stopReason is not null)
        {
            return RequestEarlyEnd(ctx, battle, $"Stopping deployment ({stopReason})");
        }

        var remainingMs =
            wait.DurationMs
            - WorkflowEngine.GetPauseAdjustedElapsedMs(
                wait.Timer,
                wait.PausedBaselineMs,
                battle.BattleOptions.PausedMs
            );
        if (remainingMs <= 0)
        {
            battle.ActiveWait = null;
            battle.StepIndex++;
            return 0;
        }

        return (int)Math.Min(WorkflowEngine.PollMs, remainingMs);
    }

    private async Task<bool> ExecuteDropStepAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CsvDropStep dropStep,
        CancellationToken cancellationToken
    )
    {
        var action = dropStep.Action;
        if (string.Equals(action.Troop, "REMAIN", StringComparison.OrdinalIgnoreCase))
        {
            await DeployRemainingAsync(
                    ctx,
                    battle,
                    action,
                    battle.DropVectors,
                    barJustRefreshed: false,
                    cancellationToken
                )
                .ConfigureAwait(false);
            return true;
        }

        var troopKey = action.Troop;
        if (string.Equals(action.Troop, "AnyS", StringComparison.OrdinalIgnoreCase))
        {
            DeploymentSlot? siege = null;
            for (var i = 0; i < battle.AttackBar.Slots.Count; i++)
            {
                var candidate = battle.AttackBar.Slots[i];
                if (
                    candidate.Quantity > 0
                    && AttackBarCatalog.Lookup(candidate.TroopKey)?.Kind == TroopKind.Siege
                )
                {
                    siege = candidate;
                    break;
                }
            }

            if (siege is null)
            {
                ctx.Logger.Debug("Skipping AnyS: no siege slot remaining");
                return false;
            }

            troopKey = siege.TroopKey;
        }

        var detector = AttackBarCatalog.Lookup(troopKey);
        var troopKind = detector?.Kind ?? TroopKind.Troop;
        var heroIndex = troopKind == TroopKind.Hero ? CsvHeroDeployment.IndexOf(troopKey) : -1;
        var initialSlotIndex = FindDeploymentSlotIndex(battle.AttackBar.Slots, troopKey);
        var postTapElapsedMs = 0;
        var performedWork = false;

        if (initialSlotIndex < 0)
        {
            if (
                heroIndex >= 0
                && battle.AttackBar.DeployedFixedSlots.Contains(troopKey)
                && battle.Heroes.Tracker.IsPowerCheckPending(heroIndex)
            )
            {
                performedWork = true;
                bool aborted;
                (aborted, postTapElapsedMs) = await TryTriggerScriptedHeroAbilityAsync(
                        ctx,
                        battle,
                        troopKey,
                        heroIndex,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (aborted)
                {
                    return true;
                }
            }
            else
            {
                ctx.Logger.Debug($"Skipping {action.Troop}: not present on attack bar");
                return false;
            }
        }
        else
        {
            var preferredSlotCenter = battle.AttackBar.Slots[initialSlotIndex].Center;
            var isSpecialDrop = detector?.FixedQuantity == true;
            var quantity = action.Quantity.Pick(Random.Shared);
            var targets = BuildDropTargets(battle, action, quantity);

            if (targets.Count == 0)
            {
                ctx.Logger.Warn(
                    $"Skipping {troopKey}: no valid points for vectors=[{string.Join(',', action.Vectors)}] indexes=[{string.Join(',', action.Indexes)}]"
                );
            }
            else
            {
                performedWork = true;
                ctx.Logger.Info(
                    isSpecialDrop && quantity == 1
                        ? $"Dropping {troopKey}"
                        : $"Dropping {quantity}x {troopKey}"
                );
                postTapElapsedMs = await DeployTargetsAsync(
                        ctx,
                        battle,
                        action,
                        troopKey,
                        troopKind,
                        heroIndex,
                        isSpecialDrop,
                        preferredSlotCenter,
                        targets,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }

            battle.Heroes.SuppressWardenCheck =
                isSpecialDrop
                && heroIndex == CsvHeroDeployment.WardenIndex
                && (!action.SleepAfter.Parsed || action.SleepAfter.Min < WardenSuppressThresholdMs);
        }

        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return true;
        }

        var hasCsvSleepAfter = action.SleepAfter.Parsed;
        var csvSleepAfter = hasCsvSleepAfter
            ? Math.Max(0, action.SleepAfter.Pick(Random.Shared))
            : 0;
        var sleepAfter = hasCsvSleepAfter
            ? Math.Max(0, csvSleepAfter - postTapElapsedMs)
            : DropGeometry.NextRandomDelayMs(Random.Shared);

        var suppressWarden =
            sleepAfter <= WardenSuppressThresholdMs && battle.Heroes.SuppressWardenCheck;

        if (sleepAfter > 0)
        {
            if (suppressWarden && heroIndex == CsvHeroDeployment.WardenIndex)
            {
                ctx.Logger.Debug($"Suppressing Warden health check during sleepMs={sleepAfter}");
            }

            if (
                await SleepGuardedAsync(ctx, battle, sleepAfter, suppressWarden, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                return true;
            }
        }

        if (!suppressWarden && battle.Heroes.SuppressWardenCheck)
        {
            battle.Heroes.SuppressWardenCheck = false;
            performedWork = true;
            await CheckDueHeroesAsync(
                    ctx,
                    battle,
                    suppressWarden: false,
                    minIntervalMs: 0,
                    providedFrame: null,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        return performedWork;
    }

    private static List<DropTarget> BuildDropTargets(
        BattleSession battle,
        CsvDropAction action,
        int quantity
    )
    {
        List<DropTarget> targets = [];
        if (quantity <= 0 || action.Indexes.Count == 0 || action.Vectors.Count == 0)
        {
            return targets;
        }

        var quantityPerPoint = quantity / action.Indexes.Count;
        var extra = quantity % action.Indexes.Count;
        var activeIndexes = Math.Min(action.Indexes.Count, quantity);
        DropTarget? pending = null;

        for (var indexPosition = 0; indexPosition < activeIndexes; indexPosition++)
        {
            var targetQuantity = quantityPerPoint + (indexPosition < extra ? 1 : 0);
            var index = action.Indexes[indexPosition];
            if (targetQuantity <= 0 || index < 1)
            {
                continue;
            }

            var addedForIndex = false;
            for (var vectorIndex = 0; vectorIndex < action.Vectors.Count; vectorIndex++)
            {
                var label = action.Vectors[vectorIndex];
                if (
                    !battle.DropVectors.TryGetValue(label, out var labelPoints)
                    || index > labelPoints.Count
                )
                {
                    continue;
                }

                if (pending is { } previous)
                {
                    targets.Add(
                        addedForIndex
                            ? previous
                            : previous with
                            {
                                ChangePointDelayMs = PickDelayOrFallback(
                                    action.IndexChangeDelay,
                                    Random.Shared
                                ),
                            }
                    );
                }

                pending = new DropTarget(
                    label,
                    index,
                    labelPoints[index - 1],
                    targetQuantity,
                    ChangePointDelayMs: null
                );
                addedForIndex = true;
            }
        }

        if (pending is { } lastTarget)
        {
            targets.Add(lastTarget);
        }

        return targets;
    }

    private async Task<int> DeployTargetsAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CsvDropAction action,
        string troopKey,
        TroopKind troopKind,
        int heroIndex,
        bool isSpecialDrop,
        Point preferredSlotCenter,
        List<DropTarget> targets,
        CancellationToken cancellationToken
    )
    {
        var attackBar = battle.AttackBar;
        var droppedAny = false;
        int? pendingChangeDelayMs = null;
        var postTapElapsedMs = 0;

        for (var targetIndex = 0; targetIndex < targets.Count; targetIndex++)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            if (FindDeploymentSlotIndex(attackBar.Slots, troopKey, preferredSlotCenter) < 0)
            {
                if (!isSpecialDrop)
                {
                    ctx.Logger.Debug(
                        $"troop={troopKey} exhausted targetIndex={targetIndex}/{targets.Count}"
                    );
                }
                break;
            }

            var target = targets[targetIndex];
            if (isSpecialDrop && droppedAny)
            {
                var delayMs = pendingChangeDelayMs
                    ?? PickDelayOrFallback(action.TapDelay, Random.Shared);
                pendingChangeDelayMs = null;
                if (
                    delayMs > 0
                    && await SleepGuardedAsync(
                            ctx,
                            battle,
                            delayMs,
                            suppressWarden: false,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    break;
                }
            }

            var tapPoints = TapPointSource.Create(ctx.Logger, battle, target, troopKey);
            var tapCount = isSpecialDrop ? 1 : target.Quantity;
            var exhausted = false;

            for (var tap = 0; tap < tapCount; tap++)
            {
                if (
                    IsBattleAborted(ctx, battle, cancellationToken)
                    || await CheckDueHeroesAsync(
                            ctx,
                            battle,
                            suppressWarden: false,
                            minIntervalMs: isSpecialDrop ? 0 : HeroMidDropCheckThrottleMs,
                            providedFrame: null,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    exhausted = true;
                    break;
                }

                var tapPoint = tapPoints.Next(ctx.Logger, tap, tapCount);

                if (isSpecialDrop)
                {
                    var (tapOutcome, updatedCenter, elapsedMs) = await TryTapSpecialSlotAsync(
                            ctx,
                            battle,
                            troopKey,
                            heroIndex,
                            preferredSlotCenter,
                            tapPoint,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    preferredSlotCenter = updatedCenter;
                    if (tapOutcome != PreTapOutcome.Ready)
                    {
                        exhausted = true;
                        break;
                    }

                    postTapElapsedMs = elapsedMs;
                    droppedAny = true;
                    pendingChangeDelayMs = target.ChangePointDelayMs;
                    var droppedIndex = FindDeploymentSlotIndex(
                        attackBar.Slots,
                        troopKey,
                        preferredSlotCenter
                    );
                    var droppedSlot = droppedIndex >= 0 ? attackBar.Slots[droppedIndex] : null;
                    if (heroIndex >= 0)
                    {
                        battle.Heroes.Tracker.MarkDropped(heroIndex);
                        if (droppedSlot is not null)
                        {
                            battle.Heroes.DroppedSlots[troopKey] = droppedSlot;
                        }
                    }

                    if (troopKind == TroopKind.Siege && droppedSlot is not null)
                    {
                        attackBar.DroppedSiegeSlot = droppedSlot;
                    }

                    if (droppedIndex >= 0)
                    {
                        var remainingQuantity = droppedSlot!.Quantity - 1;
                        attackBar.Slots[droppedIndex] = droppedSlot with
                        {
                            Quantity = remainingQuantity,
                        };
                        var markedDeployed =
                            remainingQuantity <= 0
                            && FindDeploymentSlotIndex(
                                attackBar.Slots,
                                troopKey,
                                preferredSlotCenter
                            ) < 0;
                        if (markedDeployed)
                        {
                            attackBar.DeployedFixedSlots.Add(troopKey);
                        }
                        ctx.Logger.Debug(
                            $"troop={troopKey} slotIndex={droppedIndex} remainingQty={remainingQuantity} markedDeployed={markedDeployed}"
                        );
                    }
                    else
                    {
                        attackBar.DeployedFixedSlots.Add(troopKey);
                        ctx.Logger.Debug($"troop={troopKey} slotIndex=-1 markedDeployed=true");
                    }
                }
                else
                {
                    var (tapOutcome, updatedCenter) = await TryTapNormalSlotAsync(
                            ctx,
                            battle,
                            troopKey,
                            preferredSlotCenter,
                            tapPoint,
                            forcePreCheck: false,
                            checkHeroesOnPopup: true,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    preferredSlotCenter = updatedCenter;
                    if (tapOutcome != PreTapOutcome.Ready)
                    {
                        exhausted = true;
                        break;
                    }

                    postTapElapsedMs = 0;
                    ConsumeDeploymentSlot(attackBar.Slots, troopKey, preferredSlotCenter);
                    var tapDelayMs = PickDelayOrFallback(action.TapDelay, Random.Shared);
                    if (
                        await DelayAfterTapAsync(ctx, battle, tapDelayMs, cancellationToken)
                            .ConfigureAwait(false)
                    )
                    {
                        exhausted = true;
                        break;
                    }
                }
            }

            if (exhausted || IsBattleAborted(ctx, battle, cancellationToken))
            {
                break;
            }

            if (
                !isSpecialDrop
                && target.ChangePointDelayMs is int changeDelayMs and > 0
                && await SleepGuardedAsync(
                        ctx,
                        battle,
                        changeDelayMs,
                        suppressWarden: false,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                break;
            }
        }

        return postTapElapsedMs;
    }

    private async Task<(
        PreTapOutcome Outcome,
        Point PreferredSlotCenter,
        int PostTapElapsedMs
    )> TryTapSpecialSlotAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        int heroIndex,
        Point preferredSlotCenter,
        Point tapPoint,
        CancellationToken cancellationToken
    )
    {
        var attackBar = battle.AttackBar;
        var settleMs = heroIndex >= 0 ? HeroSelectSettleMs : SpecialSlotSelectSettleMs;
        long? popupStartedAt = null;
        while (true)
        {
            PreTapOutcome preTap;
            (preTap, preferredSlotCenter, popupStartedAt) = await PrepareSlotBeforeTapAsync(
                    ctx,
                    battle,
                    troopKey,
                    preferredSlotCenter,
                    settleMs,
                    forceCheck: true,
                    checkHeroesOnPopup: true,
                    popupStartedAt,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (preTap == PreTapOutcome.Retry)
            {
                continue;
            }
            if (preTap != PreTapOutcome.Ready)
            {
                return (preTap, preferredSlotCenter, 0);
            }

            battle.Phase.EnsureBattleTimerStarted(battle.BattleOptions.PausedMs);
            await ctx
                .Device.TapAsync(tapPoint.X, tapPoint.Y, 0, cancellationToken)
                .ConfigureAwait(false);

            if (!ctx.Config.BattleOptionsMonitoring)
            {
                return (PreTapOutcome.Ready, preferredSlotCenter, 0);
            }

            var postTapTimer = Stopwatch.StartNew();
            await Vision
                .DelayAsync(AndroidConstants.DefaultTapDelayMs, cancellationToken)
                .ConfigureAwait(false);
            var postFrame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
            var postOptions = await _battleOptions
                .HandleCurrentFrameAsync(ctx, postFrame, forceCheck: true, cancellationToken)
                .ConfigureAwait(false);
            if (postOptions.Outcome == BattleOptionsOutcome.None)
            {
                await WorkflowEngine
                    .TryActivateBattleSpeedAsync(
                        ctx,
                        battle.Phase,
                        postFrame,
                        cancellationToken,
                        requireBattleTimerStarted: true
                    )
                    .ConfigureAwait(false);
                return (
                    PreTapOutcome.Ready,
                    preferredSlotCenter,
                    (int)postTapTimer.ElapsedMilliseconds
                );
            }

            if (
                postOptions.Outcome is BattleOptionsOutcome.Final or BattleOptionsOutcome.Unresolved
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return (PreTapOutcome.Abort, preferredSlotCenter, 0);
            }

            if (heroIndex >= 0)
            {
                (var alreadyDeployed, popupStartedAt) = await VerifyHeroDeployedAfterPopupAsync(
                        ctx,
                        battle,
                        troopKey,
                        heroIndex,
                        preferredSlotCenter,
                        postOptions.CleanPage0Frame,
                        popupStartedAt,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                if (IsBattleAborted(ctx, battle, cancellationToken))
                {
                    return (PreTapOutcome.Abort, preferredSlotCenter, 0);
                }

                if (alreadyDeployed)
                {
                    ctx.Logger.Debug(
                        $"troop={troopKey} confirmed deployed despite Battle Options popup"
                    );
                    return (PreTapOutcome.Ready, preferredSlotCenter, 0);
                }
            }

            if (
                await CheckDueHeroesAsync(
                        ctx,
                        battle,
                        suppressWarden: false,
                        minIntervalMs: 0,
                        providedFrame: null,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return (PreTapOutcome.Abort, preferredSlotCenter, 0);
            }

            preferredSlotCenter = RefreshPreferredSlotCenter(
                attackBar.Slots,
                troopKey,
                preferredSlotCenter
            );
            bool canRetry;
            (canRetry, popupStartedAt) = TryLogDropPopupRetry(
                ctx.Logger,
                troopKey,
                "drop tap blocked by Battle Options popup",
                popupStartedAt
            );
            if (!canRetry)
            {
                return (PreTapOutcome.Stop, preferredSlotCenter, 0);
            }
        }
    }

    private async Task<(PreTapOutcome Outcome, Point PreferredSlotCenter)> TryTapNormalSlotAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        Point preferredSlotCenter,
        Point tapPoint,
        bool forcePreCheck,
        bool checkHeroesOnPopup,
        CancellationToken cancellationToken
    )
    {
        long? popupStartedAt = null;
        while (true)
        {
            PreTapOutcome preTap;
            (preTap, preferredSlotCenter, popupStartedAt) = await PrepareSlotBeforeTapAsync(
                    ctx,
                    battle,
                    troopKey,
                    preferredSlotCenter,
                    SlotSelectSettleMs,
                    forcePreCheck,
                    checkHeroesOnPopup,
                    popupStartedAt,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (preTap == PreTapOutcome.Retry)
            {
                forcePreCheck = true;
                continue;
            }
            if (preTap != PreTapOutcome.Ready)
            {
                return (preTap, preferredSlotCenter);
            }

            battle.Phase.EnsureBattleTimerStarted(battle.BattleOptions.PausedMs);
            await ctx
                .Device.TapAsync(tapPoint.X, tapPoint.Y, 0, cancellationToken)
                .ConfigureAwait(false);
            return (PreTapOutcome.Ready, preferredSlotCenter);
        }
    }

    private async Task<bool> SleepGuardedAsync(
        WorkflowContext ctx,
        BattleSession battle,
        int milliseconds,
        bool suppressWarden,
        CancellationToken cancellationToken
    )
    {
        if (
            !ctx.Config.BattleOptionsMonitoring && !battle.Heroes.Tracker.AnyPending(suppressWarden)
        )
        {
            await Vision.DelayAsync(milliseconds, cancellationToken).ConfigureAwait(false);
            return IsBattleAborted(ctx, battle, cancellationToken);
        }

        var pausedBaselineMs = battle.BattleOptions.PausedMs;
        var sleepTimer = Stopwatch.StartNew();
        while (true)
        {
            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                return true;
            }

            if (
                battle.Heroes.Tracker.AnyDue(suppressWarden)
                && await CheckDueHeroesAsync(
                        ctx,
                        battle,
                        suppressWarden,
                        minIntervalMs: 0,
                        providedFrame: null,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return true;
            }

            var remainingMs =
                milliseconds
                - WorkflowEngine.GetPauseAdjustedElapsedMs(
                    sleepTimer,
                    pausedBaselineMs,
                    battle.BattleOptions.PausedMs
                );
            if (remainingMs <= 0)
            {
                break;
            }

            await Vision
                .DelayAsync((int)Math.Min(WorkflowEngine.PollMs, remainingMs), cancellationToken)
                .ConfigureAwait(false);

            if (IsBattleAborted(ctx, battle, cancellationToken))
            {
                return true;
            }

            // Skip the throttled popup check when a hero is due so CheckDueHeroesAsync
            // captures once and runs Battle Options + hero checks on that same frame.
            if (ctx.Config.BattleOptionsMonitoring && !battle.Heroes.Tracker.AnyDue(suppressWarden))
            {
                var optionsResult = await _battleOptions
                    .HandleCurrentFrameAsync(
                        ctx,
                        candidateFrame: null,
                        forceCheck: false,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (
                    optionsResult.Outcome == BattleOptionsOutcome.Final
                    || IsBattleAborted(ctx, battle, cancellationToken)
                )
                {
                    return true;
                }
                if (optionsResult.Outcome == BattleOptionsOutcome.Unresolved)
                {
                    break;
                }
            }
        }

        return IsBattleAborted(ctx, battle, cancellationToken);
    }

    private async Task DeployRemainingAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CsvDropAction action,
        IReadOnlyDictionary<string, IReadOnlyList<Point>> vectors,
        bool barJustRefreshed,
        CancellationToken cancellationToken
    )
    {
        var attackBar = battle.AttackBar;
        while (!IsBattleAborted(ctx, battle, cancellationToken))
        {
            var handledBeforePass = battle.BattleOptions.MidBattleHandledCount;
            if (barJustRefreshed)
            {
                barJustRefreshed = false;
            }
            else if (
                await RefreshAttackBarIfNeededAsync(
                        ctx,
                        battle,
                        suppressWarden: false,
                        cancellationToken
                    )
                    .ConfigureAwait(false) || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return;
            }

            battle.RemainHandledCount = battle.BattleOptions.MidBattleHandledCount;
            List<DeploymentSlot> remainingSlots = [];
            for (var i = 0; i < attackBar.Slots.Count; i++)
            {
                var slot = attackBar.Slots[i];
                if (
                    slot.Quantity > 0
                    && AttackBarCatalog.Lookup(slot.TroopKey)?.Kind == TroopKind.Troop
                )
                {
                    remainingSlots.Add(slot);
                }
            }

            if (remainingSlots.Count == 0)
            {
                return;
            }

            remainingSlots.Sort(CompareSlots);
            ctx.Logger.Info($"Deploying {remainingSlots.Count} remaining troop slot(s)");
            ctx.Logger.Debug($"slots=[{FormatAttackBarSummary(remainingSlots)}]");

            foreach (var remainSlot in remainingSlots)
            {
                if (
                    await CheckDueHeroesAsync(
                            ctx,
                            battle,
                            suppressWarden: false,
                            minIntervalMs: 0,
                            providedFrame: null,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    return;
                }

                if (
                    await DeployRemainingSlotAsync(
                            ctx,
                            battle,
                            action,
                            remainSlot,
                            vectors,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    return;
                }
            }

            if (battle.BattleOptions.MidBattleHandledCount <= handledBeforePass)
            {
                return;
            }
        }
    }

    private async Task<bool> DeployRemainingSlotAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CsvDropAction action,
        DeploymentSlot remainSlot,
        IReadOnlyDictionary<string, IReadOnlyList<Point>> vectors,
        CancellationToken cancellationToken
    )
    {
        var targets = ResolveRemainingDropTargets(
            action,
            remainSlot.Quantity,
            vectors,
            Random.Shared
        );
        if (targets.Count == 0)
        {
            ctx.Logger.Warn(
                $"Skipping {remainSlot.TroopKey}: no valid points for vectors=[{string.Join(',', action.Vectors)}] indexes=[{string.Join(',', action.Indexes)}]"
            );
        }
        else
        {
            var attackBar = battle.AttackBar;
            var preferredSlotCenter = remainSlot.Center;
            var firedTaps = 0;
            var lastSyncedFiredTaps = 0;
            long? missingSlotSince = null;

            foreach (var target in targets)
            {
                if (IsBattleAborted(ctx, battle, cancellationToken))
                {
                    return true;
                }

                if (
                    FindDeploymentSlotIndex(
                        attackBar.Slots,
                        remainSlot.TroopKey,
                        preferredSlotCenter
                    ) < 0
                )
                {
                    break;
                }

                var tapPoints = TapPointSource.Create(
                    ctx.Logger,
                    battle,
                    target,
                    remainSlot.TroopKey,
                    logPrefix: "remain "
                );
                var exhausted = false;
                var forceNextPreCheck = false;

                for (var tap = 0; tap < target.Quantity; )
                {
                    if (
                        IsBattleAborted(ctx, battle, cancellationToken)
                        || await CheckDueHeroesAsync(
                                ctx,
                                battle,
                                suppressWarden: false,
                                minIntervalMs: HeroMidDropCheckThrottleMs,
                                providedFrame: null,
                                cancellationToken
                            )
                            .ConfigureAwait(false)
                    )
                    {
                        return true;
                    }

                    if (
                        firedTaps > 0
                        && firedTaps != lastSyncedFiredTaps
                        && firedTaps % LiveQuantityCheckIntervalTaps == 0
                    )
                    {
                        lastSyncedFiredTaps = firedTaps;
                        LiveSyncOutcome syncOutcome;
                        (syncOutcome, preferredSlotCenter, missingSlotSince) =
                            await TrySyncLiveSlotQuantityAsync(
                                    ctx,
                                    battle,
                                    remainSlot.TroopKey,
                                    preferredSlotCenter,
                                    missingSlotSince,
                                    cancellationToken
                                )
                                .ConfigureAwait(false);
                        if (syncOutcome == LiveSyncOutcome.Aborted)
                        {
                            return true;
                        }
                        if (syncOutcome == LiveSyncOutcome.Exhausted)
                        {
                            exhausted = true;
                            break;
                        }
                        if (syncOutcome == LiveSyncOutcome.RetryTap)
                        {
                            forceNextPreCheck = true;
                            continue;
                        }
                    }

                    var tapPoint = tapPoints.Next(ctx.Logger, tap, target.Quantity);

                    var (tapOutcome, updatedCenter) = await TryTapNormalSlotAsync(
                            ctx,
                            battle,
                            remainSlot.TroopKey,
                            preferredSlotCenter,
                            tapPoint,
                            forceNextPreCheck,
                            checkHeroesOnPopup: false,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    preferredSlotCenter = updatedCenter;
                    forceNextPreCheck = false;
                    if (tapOutcome == PreTapOutcome.Abort)
                    {
                        return true;
                    }
                    if (tapOutcome != PreTapOutcome.Ready)
                    {
                        exhausted = true;
                        break;
                    }

                    ConsumeDeploymentSlot(
                        attackBar.Slots,
                        remainSlot.TroopKey,
                        preferredSlotCenter
                    );
                    firedTaps++;
                    tap++;

                    var tapDelayMs = PickDelayOrFallback(action.TapDelay, Random.Shared);
                    if (
                        await DelayAfterTapAsync(ctx, battle, tapDelayMs, cancellationToken)
                            .ConfigureAwait(false)
                    )
                    {
                        return true;
                    }
                }

                if (exhausted)
                {
                    break;
                }

                if (
                    target.ChangePointDelayMs is int changeDelayMs and > 0
                    && await SleepGuardedAsync(
                            ctx,
                            battle,
                            changeDelayMs,
                            suppressWarden: false,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    return true;
                }
            }
        }

        var sleepAfter = PickDelayOrFallback(action.SleepAfter, Random.Shared);
        return await SleepGuardedAsync(
                ctx,
                battle,
                sleepAfter + RemainSlotSleepMs,
                suppressWarden: false,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private async Task<(
        PreTapOutcome Outcome,
        Point PreferredSlotCenter,
        long? PopupStartedAt
    )> PrepareSlotBeforeTapAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        Point preferredSlotCenter,
        int settleMs,
        bool forceCheck,
        bool checkHeroesOnPopup,
        long? popupStartedAt,
        CancellationToken cancellationToken
    )
    {
        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return (PreTapOutcome.Abort, preferredSlotCenter, popupStartedAt);
        }

        var attackBar = battle.AttackBar;
        var slotIndex = FindDeploymentSlotIndex(attackBar.Slots, troopKey, preferredSlotCenter);
        if (slotIndex < 0)
        {
            return (PreTapOutcome.Stop, preferredSlotCenter, popupStartedAt);
        }

        var selectedSlot = attackBar.Slots[slotIndex];
        preferredSlotCenter = selectedSlot.Center;

        async Task<(
            PreTapOutcome Outcome,
            Point PreferredSlotCenter,
            long? PopupStartedAt
        )> HandleMidBattleRetryAsync(
            Point currentCenter,
            string detail,
            long? currentPopupStartedAt
        )
        {
            if (
                checkHeroesOnPopup
                && await CheckDueHeroesAsync(
                        ctx,
                        battle,
                        suppressWarden: false,
                        minIntervalMs: 0,
                        providedFrame: null,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return (PreTapOutcome.Abort, currentCenter, currentPopupStartedAt);
            }

            var refreshedCenter = RefreshPreferredSlotCenter(
                attackBar.Slots,
                troopKey,
                currentCenter
            );
            var (canRetry, updatedPopupStartedAt) = TryLogDropPopupRetry(
                ctx.Logger,
                troopKey,
                detail,
                currentPopupStartedAt
            );
            return (
                canRetry ? PreTapOutcome.Retry : PreTapOutcome.Stop,
                refreshedCenter,
                updatedPopupStartedAt
            );
        }

        if (attackBar.Page != selectedSlot.Page)
        {
            var pageOptions = await _battleOptions
                .HandleCurrentFrameAsync(
                    ctx,
                    candidateFrame: null,
                    forceCheck: true,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (pageOptions.Outcome == BattleOptionsOutcome.MidBattle)
            {
                return await HandleMidBattleRetryAsync(
                        preferredSlotCenter,
                        "page switch interrupted by Battle Options popup",
                        popupStartedAt
                    )
                    .ConfigureAwait(false);
            }

            if (
                pageOptions.Outcome != BattleOptionsOutcome.None
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return (PreTapOutcome.Abort, preferredSlotCenter, popupStartedAt);
            }

            await DragAttackBarAsync(ctx, attackBar, selectedSlot.Page, cancellationToken)
                .ConfigureAwait(false);
        }

        var justSelected = false;
        if (
            !string.Equals(attackBar.SelectedTroopKey, troopKey, StringComparison.OrdinalIgnoreCase)
            || attackBar.SelectedSlotCenter != selectedSlot.Center
        )
        {
            await ctx
                .Device.TapAsync(selectedSlot.Center.X, selectedSlot.Center.Y, 0, cancellationToken)
                .ConfigureAwait(false);
            attackBar.SelectedTroopKey = troopKey;
            attackBar.SelectedSlotCenter = selectedSlot.Center;
            justSelected = true;
            await Vision.DelayAsync(settleMs, cancellationToken).ConfigureAwait(false);
        }

        if (ctx.Config.BattleOptionsMonitoring)
        {
            var preOptions = await _battleOptions
                .HandleCurrentFrameAsync(
                    ctx,
                    candidateFrame: null,
                    forceCheck: forceCheck || justSelected,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (
                preOptions.Outcome is BattleOptionsOutcome.Final or BattleOptionsOutcome.Unresolved
                || IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                return (PreTapOutcome.Abort, preferredSlotCenter, popupStartedAt);
            }
            if (preOptions.Outcome == BattleOptionsOutcome.MidBattle)
            {
                return await HandleMidBattleRetryAsync(
                        preferredSlotCenter,
                        "interrupted by Battle Options popup before tap",
                        popupStartedAt
                    )
                    .ConfigureAwait(false);
            }
        }

        return (PreTapOutcome.Ready, preferredSlotCenter, popupStartedAt);
    }

    private static Point RefreshPreferredSlotCenter(
        List<DeploymentSlot> slots,
        string troopKey,
        Point preferredSlotCenter
    )
    {
        var refreshedIndex = FindDeploymentSlotIndex(slots, troopKey, preferredSlotCenter);
        return refreshedIndex >= 0 ? slots[refreshedIndex].Center : preferredSlotCenter;
    }

    private static (bool CanRetry, long? PopupStartedAt) TryLogDropPopupRetry(
        Logger logger,
        string troopKey,
        string detail,
        long? popupStartedAt
    )
    {
        var (canRetry, updatedPopupStartedAt) = CheckPopupRetry(popupStartedAt);
        if (!canRetry)
        {
            logger.Warn(
                $"Gave up dropping {troopKey} after {PopupRetryTimeoutMs / 1000}s of Battle Options interruptions"
            );
            return (false, updatedPopupStartedAt);
        }

        var elapsedMs = (int)
            Stopwatch.GetElapsedTime(updatedPopupStartedAt!.Value).TotalMilliseconds;
        logger.Debug(
            $"troop={troopKey} interrupted='{detail}' elapsedMs={elapsedMs} limitMs={PopupRetryTimeoutMs}"
        );
        return (true, updatedPopupStartedAt);
    }

    private async Task<bool> DelayAfterTapAsync(
        WorkflowContext ctx,
        BattleSession battle,
        int tapDelayMs,
        CancellationToken cancellationToken
    )
    {
        if (
            tapDelayMs > HeroMidDropCheckThrottleMs
            && (ctx.Config.BattleOptionsMonitoring || battle.Heroes.Tracker.AnyPending())
        )
        {
            return await SleepGuardedAsync(
                    ctx,
                    battle,
                    tapDelayMs,
                    suppressWarden: false,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        if (tapDelayMs > 0)
        {
            await Vision.DelayAsync(tapDelayMs, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    private async Task<(
        LiveSyncOutcome Outcome,
        Point PreferredSlotCenter,
        long? MissingSlotSince
    )> TrySyncLiveSlotQuantityAsync(
        WorkflowContext ctx,
        BattleSession battle,
        string troopKey,
        Point preferredSlotCenter,
        long? missingSlotSince,
        CancellationToken cancellationToken
    )
    {
        var attackBar = battle.AttackBar;
        var syncIndex = FindDeploymentSlotIndex(attackBar.Slots, troopKey, preferredSlotCenter);
        if (syncIndex < 0 || attackBar.Page != attackBar.Slots[syncIndex].Page)
        {
            return (LiveSyncOutcome.Continue, preferredSlotCenter, missingSlotSince);
        }

        var liveFrame = await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return (LiveSyncOutcome.Aborted, preferredSlotCenter, missingSlotSince);
        }

        var syncOptions = await _battleOptions
            .HandleCurrentFrameAsync(ctx, liveFrame, forceCheck: true, cancellationToken)
            .ConfigureAwait(false);
        if (
            syncOptions.Outcome is BattleOptionsOutcome.Final or BattleOptionsOutcome.Unresolved
            || IsBattleAborted(ctx, battle, cancellationToken)
        )
        {
            return (LiveSyncOutcome.Aborted, preferredSlotCenter, missingSlotSince);
        }
        if (syncOptions.Outcome == BattleOptionsOutcome.MidBattle)
        {
            if (
                await CheckDueHeroesAsync(
                        ctx,
                        battle,
                        suppressWarden: false,
                        minIntervalMs: 0,
                        providedFrame: null,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return (LiveSyncOutcome.Aborted, preferredSlotCenter, missingSlotSince);
            }

            var postPopupIndex = FindDeploymentSlotIndex(
                attackBar.Slots,
                troopKey,
                preferredSlotCenter
            );
            if (postPopupIndex < 0)
            {
                return (LiveSyncOutcome.Exhausted, preferredSlotCenter, missingSlotSince);
            }

            return (
                LiveSyncOutcome.RetryTap,
                attackBar.Slots[postPopupIndex].Center,
                missingSlotSince
            );
        }

        if (Vision.MatchPixels(liveFrame, ScreenCatalog.EndBattleScene))
        {
            battle.EndBattleFrame = liveFrame;
            return (LiveSyncOutcome.Aborted, preferredSlotCenter, missingSlotSince);
        }

        await WorkflowEngine
            .TryActivateBattleSpeedAsync(
                ctx,
                battle.Phase,
                liveFrame,
                cancellationToken,
                requireBattleTimerStarted: true
            )
            .ConfigureAwait(false);

        var currentSlot = attackBar.Slots[syncIndex];
        var amountMarkers = ctx.Vision.SearchTemplates(
            ScreenCatalog.AttackBarAmountMarkerSpecs,
            liveFrame,
            cancellationToken,
            ScreenCatalog.QuantityMarkerRegion(currentSlot.Center.X)
        );
        var liveQuantity = ReadTroopQuantity(
            liveFrame,
            currentSlot.Center,
            amountMarkers,
            cancellationToken,
            out var ocrDetail
        );
        if (liveQuantity is null)
        {
            if (AttackBarCatalog.Lookup(currentSlot.TroopKey) is { } detector)
            {
                var expectedSlots = 0;
                for (var slotIndex = 0; slotIndex < attackBar.Slots.Count; slotIndex++)
                {
                    if (
                        attackBar.Slots[slotIndex].Quantity > 0
                        && attackBar.Slots[slotIndex].Page == currentSlot.Page
                        && string.Equals(
                            attackBar.Slots[slotIndex].TroopKey,
                            currentSlot.TroopKey,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        expectedSlots++;
                    }
                }

                var matches = ctx.Vision.SearchTemplates(
                    detector.TemplateSpecs,
                    liveFrame,
                    cancellationToken,
                    ScreenCatalog.AttackBarRegion
                );
                var missing =
                    matches.Count == 0
                    || (
                        matches.Count < expectedSlots
                        && !matches.Any(match =>
                            Math.Abs(match.Center.X - currentSlot.Center.X)
                            < ScreenCatalog.AttackBarDuplicateRadius
                        )
                    );
                if (missing)
                {
                    if (missingSlotSince is not { } since)
                    {
                        missingSlotSince = Stopwatch.GetTimestamp();
                        ctx.Logger.Debug(
                            $"liveSync troop={troopKey} slotMissing=started limitMs={MissingLiveSlotTimeoutMs} ocr={ocrDetail}"
                        );
                    }
                    else
                    {
                        var elapsedMs = (int)Stopwatch.GetElapsedTime(since).TotalMilliseconds;
                        if (elapsedMs >= MissingLiveSlotTimeoutMs)
                        {
                            attackBar.Slots[syncIndex] = currentSlot with { Quantity = 0 };
                            ctx.Logger.Debug(
                                $"liveSync troop={troopKey} qty={currentSlot.Quantity}->0 reason=slot_vanished elapsedMs={elapsedMs} ocr={ocrDetail}"
                            );
                            return (
                                LiveSyncOutcome.Exhausted,
                                preferredSlotCenter,
                                missingSlotSince
                            );
                        }

                        ctx.Logger.Debug(
                            $"liveSync troop={troopKey} slotMissingElapsedMs={elapsedMs}/{MissingLiveSlotTimeoutMs} ocr={ocrDetail}"
                        );
                    }
                }
                else
                {
                    missingSlotSince = null;
                }
            }
        }
        else
        {
            missingSlotSince = null;
            var syncedQuantity = Math.Min(currentSlot.Quantity, Math.Max(0, liveQuantity.Value));
            if (syncedQuantity < currentSlot.Quantity)
            {
                attackBar.Slots[syncIndex] = currentSlot with { Quantity = syncedQuantity };
                ctx.Logger.Debug(
                    $"liveSync troop={troopKey} qty={currentSlot.Quantity}->{liveQuantity.Value} ocr={ocrDetail}"
                );
            }
        }

        return (LiveSyncOutcome.Continue, preferredSlotCenter, missingSlotSince);
    }

    internal static int PickDelayOrFallback(CsvRange range, Random random) =>
        range.Parsed ? Math.Max(0, range.Pick(random)) : DropGeometry.NextRandomDelayMs(random);

    internal static (int RangeX, int RangeY) GetRandomRanges(
        IReadOnlyDictionary<string, CsvDropPoint> pointDefinitions,
        string label
    )
    {
        if (
            !pointDefinitions.TryGetValue(label, out var definition)
            || (definition.BuildingTarget != CsvBuildingTarget.None && definition.Count != 1)
        )
        {
            return (DropGeometry.RandomPixelRange, DropGeometry.RandomPixelRange);
        }

        return (
            definition.RandomX ?? DropGeometry.RandomPixelRange,
            definition.RandomY ?? DropGeometry.RandomPixelRange
        );
    }

    internal static IReadOnlyList<DropTarget> ResolveRemainingDropTargets(
        CsvDropAction action,
        int totalQuantity,
        IReadOnlyDictionary<string, IReadOnlyList<Point>> dropVectors,
        Random random
    )
    {
        List<DropTarget> targets = [];
        foreach (var index in action.Indexes)
        {
            if (index < 1)
            {
                continue;
            }

            foreach (var vector in action.Vectors)
            {
                if (!dropVectors.TryGetValue(vector, out var points) || index > points.Count)
                {
                    continue;
                }

                targets.Add(new DropTarget(vector, index, points[index - 1], 0, null));
            }
        }

        if (targets.Count == 0)
        {
            return [];
        }

        var quantityPerTarget = totalQuantity / targets.Count;
        var extra = totalQuantity % targets.Count;
        var count = 0;
        for (var index = 0; index < targets.Count; index++)
        {
            var target = targets[index];
            var targetQuantity = quantityPerTarget + (index < extra ? 1 : 0);
            if (targetQuantity <= 0)
            {
                continue;
            }

            int? changeDelay = null;
            var hasNextIndex =
                index + 1 < targets.Count && targets[index + 1].Index != target.Index;
            if (hasNextIndex)
            {
                changeDelay = PickDelayOrFallback(action.IndexChangeDelay, random);
            }

            targets[count++] = target with
            {
                Quantity = targetQuantity,
                ChangePointDelayMs = changeDelay,
            };
        }

        if (count < targets.Count)
        {
            targets.RemoveRange(count, targets.Count - count);
        }

        return targets;
    }

    internal static (
        CsvDropAction Action,
        IReadOnlyDictionary<string, IReadOnlyList<Point>> DropVectors
    ) ResolveRemainPlan(
        CsvAttackScript script,
        IReadOnlyDictionary<string, IReadOnlyList<Point>> dropVectors,
        string mainSide
    )
    {
        foreach (var step in script.Steps)
        {
            if (
                step is CsvDropStep dropStep
                && string.Equals(
                    dropStep.Action.Troop,
                    "REMAIN",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                return (dropStep.Action, dropVectors);
            }
        }

        for (var i = script.Steps.Count - 1; i >= 0; i--)
        {
            if (script.Steps[i] is not CsvDropStep dropStep)
            {
                continue;
            }

            var drop = dropStep.Action;
            if (AttackBarCatalog.Lookup(drop.Troop)?.Kind != TroopKind.Troop)
            {
                continue;
            }

            var validVectors = drop
                .Vectors.Where(label =>
                    script.Points.TryGetValue(label, out var point)
                    && point.BuildingTarget == CsvBuildingTarget.None
                    && point.Offset >= 0
                    && dropVectors.TryGetValue(label, out var resolved)
                    && resolved.Count > 0
                )
                .ToArray();
            if (validVectors.Length == 0)
            {
                continue;
            }

            var validIndexes = drop
                .Indexes.Where(index =>
                    index >= 1 && validVectors.Any(label => index <= dropVectors[label].Count)
                )
                .ToArray();
            if (validIndexes.Length == 0)
            {
                continue;
            }

            return (
                new CsvDropAction(
                    validVectors,
                    validIndexes,
                    default,
                    "REMAIN",
                    default,
                    default,
                    default
                ),
                dropVectors
            );
        }

        var fallbackVectors = new Dictionary<string, IReadOnlyList<Point>>(
            StringComparer.OrdinalIgnoreCase
        )
        {
            [FallbackRemainVectorLabel] = DropGeometry.HomeVillageEdges.OutZoneFor(mainSide),
        };
        var fallbackAction = new CsvDropAction(
            [FallbackRemainVectorLabel],
            [26, 51, 76],
            default,
            "REMAIN",
            default,
            default,
            default
        );
        return (fallbackAction, fallbackVectors);
    }
}
