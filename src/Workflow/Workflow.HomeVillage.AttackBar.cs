using System.Diagnostics;
using System.Drawing;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed partial class HomeVillageWorkflow
{
    private const int UnknownAttackBarPage = -1;
    private const int MaxAttackBarSlots = 12;
    private const int ExtendedAttackBarMinSlots = 11;

    internal sealed record DeploymentSlot(
        string TroopKey,
        int Quantity,
        Point Center,
        int Page = 0
    );

    private readonly record struct SlotCandidate(
        Point Center,
        string TroopKey,
        bool FixedQuantity,
        double Score
    );

    private readonly record struct AttackBarScanResult(
        List<DeploymentSlot> Slots,
        bool PopupDetected,
        ImageFrame? CleanPage0Frame,
        bool Valid,
        bool Unresolved = false
    );

    private sealed class AttackBarState
    {
        public List<DeploymentSlot> Slots { get; } = [];
        public int Page { get; set; }
        public string? SelectedTroopKey { get; set; }
        public Point SelectedSlotCenter { get; set; }
        public HashSet<string> DeployedFixedSlots { get; } = new(StringComparer.OrdinalIgnoreCase);
        public DeploymentSlot? DroppedSiegeSlot { get; set; }

        public void ClearSelection()
        {
            SelectedTroopKey = null;
            SelectedSlotCenter = default;
        }
    }

    public void ClearAttackBarSelection()
    {
        if (_battle is not { } battle)
        {
            return;
        }

        battle.AttackBar.ClearSelection();
        if (battle.AttackBar.Page != 0)
        {
            battle.AttackBar.Page = UnknownAttackBarPage;
        }
    }

    public async Task<(
        bool InterruptedByPopup,
        ImageFrame? CleanPage0Frame
    )> RefreshAttackBarAfterPopupAsync(
        WorkflowContext ctx,
        string? originalSelectedTroopKey,
        CancellationToken cancellationToken
    )
    {
        if (_battle is not { } battle)
        {
            return (false, null);
        }

        await Vision.DelayAsync(AppConstants.Delay4Ms, cancellationToken).ConfigureAwait(false);

        var attackBar = battle.AttackBar;
        var previousBar = attackBar.Slots.ToList();
        var refreshTimer = Stopwatch.StartNew();
        List<DeploymentSlot> lastScannedBar = [];
        ImageFrame? lastCleanPage0Frame = null;
        var complete = false;

        while (
            !ctx.State.ShouldStop(cancellationToken)
            && !battle.Phase.HasTimedOut(battle.BattleOptions.PausedMs)
        )
        {
            var scan = await ScanAttackBarAsync(
                    ctx,
                    battle,
                    isInitialScan: previousBar.Count == 0,
                    previousBar,
                    allowPopupHandling: false,
                    includeDeployedFixed: true,
                    initialPage0Frame: null,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (scan.PopupDetected)
            {
                return (true, null);
            }

            if (scan.Valid)
            {
                lastScannedBar = scan.Slots;
                lastCleanPage0Frame = scan.CleanPage0Frame;
                complete = AttackBarRefreshComplete(
                    originalSelectedTroopKey,
                    lastScannedBar,
                    previousBar,
                    attackBar.DeployedFixedSlots
                );
            }

            if (complete || refreshTimer.ElapsedMilliseconds >= AppConstants.TimeoutMs)
            {
                break;
            }

            await Vision.DelayAsync(AppConstants.Delay2Ms, cancellationToken).ConfigureAwait(false);
        }

        if (
            ctx.State.ShouldStop(cancellationToken)
            || battle.Phase.HasTimedOut(battle.BattleOptions.PausedMs)
        )
        {
            return (false, null);
        }

        var mergedBar = MergeRefreshedBar(
            previousBar,
            lastScannedBar,
            attackBar.DeployedFixedSlots
        );
        ctx.Logger.Debug(
            $"Post-popup bar={FormatAttackBarSummary(mergedBar)} complete={complete} scanned={lastScannedBar.Count} elapsedMs={refreshTimer.ElapsedMilliseconds}"
        );
        attackBar.Slots.Clear();
        attackBar.Slots.AddRange(mergedBar);
        for (var i = 0; i < mergedBar.Count; i++)
        {
            var slot = mergedBar[i];
            UpdateDroppedFixedSlot(
                battle,
                slot.TroopKey,
                slot.Center,
                slot.Page,
                slot.Quantity <= 0 ? slot : null
            );
        }

        return (false, lastCleanPage0Frame);
    }

    private async Task<(List<DeploymentSlot> Slots, bool Valid)> ScanAttackBarWithPopupsAsync(
        WorkflowContext ctx,
        BattleSession battle,
        bool isInitialScan,
        List<DeploymentSlot> previousBar,
        ImageFrame? initialPage0Frame,
        CancellationToken cancellationToken
    )
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            var result = await ScanAttackBarAsync(
                    ctx,
                    battle,
                    isInitialScan,
                    previousBar,
                    allowPopupHandling: true,
                    includeDeployedFixed: false,
                    initialPage0Frame,
                    cancellationToken
                )
                .ConfigureAwait(false);
            initialPage0Frame = null;
            if (
                result.Valid
                || result.Unresolved
                || IsBattleAborted(ctx, battle, cancellationToken)
                || timer.ElapsedMilliseconds >= AppConstants.Timeout3Ms
            )
            {
                return (result.Slots, result.Valid);
            }

            await Vision.DelayAsync(AppConstants.DelayMs, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<AttackBarScanResult> ScanAttackBarAsync(
        WorkflowContext ctx,
        BattleSession battle,
        bool isInitialScan,
        List<DeploymentSlot> previousBar,
        bool allowPopupHandling,
        bool includeDeployedFixed,
        ImageFrame? initialPage0Frame,
        CancellationToken cancellationToken
    )
    {
        if (IsBattleAborted(ctx, battle, cancellationToken))
        {
            return new AttackBarScanResult([], PopupDetected: false, null, Valid: false);
        }

        var attackBar = battle.AttackBar;
        Dictionary<string, int>? previousQuantities = null;
        List<DeploymentSlot> scanned = [];
        var firstPageCandidateCount = 0;
        ImageFrame? cleanPage0Frame = null;
        var reuseInitialPage0Frame = initialPage0Frame is not null && attackBar.Page == 0;

        for (var scanPage = 0; scanPage < 2; scanPage++)
        {
            ImageFrame currentScanFrame;
            if (scanPage == 0)
            {
                if (attackBar.Page != 0)
                {
                    if (ctx.Config.BattleOptionsMonitoring)
                    {
                        var preDragFrame = await ctx
                            .Vision.CaptureAsync(cancellationToken)
                            .ConfigureAwait(false);
                        if (BattleOptionsHandler.DetectPopup(preDragFrame) is not null)
                        {
                            return await HandleScanPopupAsync(
                                    ctx,
                                    battle,
                                    preDragFrame,
                                    allowPopupHandling,
                                    cancellationToken
                                )
                                .ConfigureAwait(false);
                        }
                    }

                    await DragAttackBarAsync(ctx, attackBar, targetPage: 0, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (IsBattleAborted(ctx, battle, cancellationToken))
                {
                    return new AttackBarScanResult([], PopupDetected: false, null, Valid: false);
                }

                currentScanFrame = reuseInitialPage0Frame
                    ? initialPage0Frame!
                    : await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (firstPageCandidateCount < ExtendedAttackBarMinSlots)
                {
                    break;
                }

                ctx.Logger.Debug(
                    $"page0Candidates={firstPageCandidateCount} >= {ExtendedAttackBarMinSlots}; scanning page=1"
                );
                await DragAttackBarAsync(ctx, attackBar, targetPage: 1, cancellationToken)
                    .ConfigureAwait(false);

                if (IsBattleAborted(ctx, battle, cancellationToken))
                {
                    return new AttackBarScanResult([], PopupDetected: false, null, Valid: false);
                }

                currentScanFrame = await ctx
                    .Vision.CaptureAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            if (
                ctx.Config.BattleOptionsMonitoring
                && BattleOptionsHandler.DetectPopup(currentScanFrame) is not null
            )
            {
                return await HandleScanPopupAsync(
                        ctx,
                        battle,
                        currentScanFrame,
                        allowPopupHandling,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }

            var matches = ctx.Vision.SearchTemplates(
                AttackBarCatalog.Specs,
                currentScanFrame,
                cancellationToken,
                ScreenCatalog.AttackBarRegion
            );
            List<SlotCandidate> candidates = [];
            List<MatchResult> amountMarkers = [];
            foreach (var match in matches)
            {
                if (AttackBarCatalog.LookupByTemplate(match.Key) is { } detector)
                {
                    candidates.Add(
                        new SlotCandidate(
                            match.Center,
                            detector.TroopKey,
                            detector.FixedQuantity,
                            match.Score
                        )
                    );
                }
                else if (
                    string.Equals(
                        match.Key,
                        ScreenCatalog.AttackBarAmountMarkerTemplateKey,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    amountMarkers.Add(match);
                }
            }

            candidates.Sort(
                static (left, right) =>
                {
                    var byScore = right.Score.CompareTo(left.Score);
                    return byScore != 0 ? byScore : left.Center.X.CompareTo(right.Center.X);
                }
            );

            List<SlotCandidate> resolved = new(candidates.Count);
            foreach (var candidate in candidates)
            {
                var duplicate = false;
                for (var i = 0; i < resolved.Count; i++)
                {
                    if (
                        Math.Abs(resolved[i].Center.X - candidate.Center.X)
                        < ScreenCatalog.AttackBarDuplicateRadius
                    )
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    resolved.Add(candidate);
                }
            }
            resolved.Sort(static (left, right) => left.Center.X.CompareTo(right.Center.X));

            if (resolved.Count > MaxAttackBarSlots)
            {
                ctx.Logger.Warn(
                    $"page={scanPage} candidates={resolved.Count} exceeds cap={MaxAttackBarSlots}; truncating"
                );
            }

            var slotLimit = Math.Min(resolved.Count, MaxAttackBarSlots);
            List<DeploymentSlot> pageSlots = new(slotLimit);
            for (var i = 0; i < slotLimit; i++)
            {
                var candidate = resolved[i];
                var troopKey = candidate.TroopKey;
                if (
                    candidate.FixedQuantity
                    && !includeDeployedFixed
                    && attackBar.DeployedFixedSlots.Contains(troopKey)
                )
                {
                    UpdateDroppedFixedSlot(battle, troopKey, candidate.Center, scanPage);
                    continue;
                }

                var ocrDetail = "fixed";
                var readQuantity = candidate.FixedQuantity
                    ? 1
                    : ReadTroopQuantity(
                        currentScanFrame,
                        candidate.Center,
                        amountMarkers,
                        cancellationToken,
                        out ocrDetail
                    );
                var quantity = readQuantity ?? 0;
                if (readQuantity is null)
                {
                    string fallbackReason;
                    if (isInitialScan)
                    {
                        if (
                            battle.Script.Train.TryGetValue(troopKey, out var trained)
                            && trained > 0
                        )
                        {
                            quantity = trained;
                            fallbackReason = $"trained={trained}";
                        }
                        else
                        {
                            fallbackReason = "not_in_TRAIN";
                        }
                    }
                    else if (
                        previousBar.Count > 0
                        && (previousQuantities ??= SumQuantitiesByTroop(previousBar)).TryGetValue(
                            troopKey,
                            out var previous
                        )
                    )
                    {
                        quantity = previous;
                        fallbackReason = $"previous={previous}";
                    }
                    else
                    {
                        quantity = 1;
                        fallbackReason = "default=1";
                    }

                    ctx.Logger.Debug(
                        $"troop={troopKey} pos=({candidate.Center.X},{candidate.Center.Y}) page={scanPage} markers={amountMarkers.Count} ocr={ocrDetail} fallbackQty={quantity} source={fallbackReason}"
                    );
                }

                if (quantity > 0)
                {
                    pageSlots.Add(
                        new DeploymentSlot(troopKey, quantity, candidate.Center, scanPage)
                    );
                }
            }

            if (scanPage == 0)
            {
                firstPageCandidateCount = resolved.Count;
                scanned.AddRange(pageSlots);
                cleanPage0Frame =
                    firstPageCandidateCount < ExtendedAttackBarMinSlots ? currentScanFrame : null;
            }
            else if (pageSlots.Count > 0)
            {
                if (scanned.Count == 0)
                {
                    scanned.AddRange(pageSlots);
                    ctx.Logger.Debug(
                        $"Added {pageSlots.Count} unique slot(s) from page=1 startIndex=0 page1Slots={pageSlots.Count}"
                    );
                }
                else
                {
                    var firstPageTroops = new HashSet<string>(
                        scanned.Count,
                        StringComparer.OrdinalIgnoreCase
                    );
                    for (var i = 0; i < scanned.Count; i++)
                    {
                        firstPageTroops.Add(scanned[i].TroopKey);
                    }

                    var startIndex = 0;
                    var lastFirstPageTroop = scanned[^1].TroopKey;
                    for (var i = 0; i < pageSlots.Count; i++)
                    {
                        if (
                            string.Equals(
                                pageSlots[i].TroopKey,
                                lastFirstPageTroop,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                        {
                            startIndex = i + 1;
                            break;
                        }
                    }

                    var added = 0;
                    for (var i = startIndex; i < pageSlots.Count; i++)
                    {
                        if (!firstPageTroops.Contains(pageSlots[i].TroopKey))
                        {
                            scanned.Add(pageSlots[i]);
                            added++;
                        }
                    }

                    if (added > 0)
                    {
                        ctx.Logger.Debug(
                            $"Added {added} unique slot(s) from page=1 startIndex={startIndex} page1Slots={pageSlots.Count}"
                        );
                    }
                }
            }
        }

        if (firstPageCandidateCount >= ExtendedAttackBarMinSlots)
        {
            await DragAttackBarAsync(ctx, attackBar, targetPage: 0, cancellationToken)
                .ConfigureAwait(false);

            if (
                ctx.Config.BattleOptionsMonitoring
                && !IsBattleAborted(ctx, battle, cancellationToken)
            )
            {
                var postBackFrame = await ctx
                    .Vision.CaptureAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (BattleOptionsHandler.DetectPopup(postBackFrame) is not null)
                {
                    return await HandleScanPopupAsync(
                            ctx,
                            battle,
                            postBackFrame,
                            allowPopupHandling,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }

                cleanPage0Frame = postBackFrame;
            }
        }

        if (allowPopupHandling)
        {
            WorkflowEngine.LogAttackBarSummary(
                ctx.Logger,
                FormatAttackBarSummary(scanned),
                isInitialScan
            );
        }

        return new AttackBarScanResult(scanned, PopupDetected: false, cleanPage0Frame, Valid: true);
    }

    private static Dictionary<string, int> SumQuantitiesByTroop(List<DeploymentSlot> slots)
    {
        Dictionary<string, int> totals = new(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in slots)
        {
            totals[slot.TroopKey] = totals.GetValueOrDefault(slot.TroopKey) + slot.Quantity;
        }

        return totals;
    }

    private async Task<AttackBarScanResult> HandleScanPopupAsync(
        WorkflowContext ctx,
        BattleSession battle,
        ImageFrame frame,
        bool allowPopupHandling,
        CancellationToken cancellationToken
    )
    {
        battle.AttackBar.Page = UnknownAttackBarPage;
        if (!allowPopupHandling)
        {
            return new AttackBarScanResult([], PopupDetected: true, null, Valid: false);
        }

        var optionsResult = await _battleOptions
            .HandleCurrentFrameAsync(ctx, frame, forceCheck: true, cancellationToken)
            .ConfigureAwait(false);
        return optionsResult.Outcome == BattleOptionsOutcome.MidBattle
            ? new AttackBarScanResult(
                [.. battle.AttackBar.Slots],
                PopupDetected: false,
                null,
                Valid: true
            )
            : new AttackBarScanResult(
                [],
                PopupDetected: false,
                null,
                Valid: false,
                Unresolved: optionsResult.Outcome == BattleOptionsOutcome.Unresolved
            );
    }

    private static void UpdateDroppedFixedSlot(
        BattleSession battle,
        string troopKey,
        Point center,
        int page,
        DeploymentSlot? existingZeroed = null
    )
    {
        var updateHero = battle.Heroes.DroppedSlots.ContainsKey(troopKey);
        var updateSiege =
            battle.AttackBar.DroppedSiegeSlot is { } siege
            && string.Equals(siege.TroopKey, troopKey, StringComparison.OrdinalIgnoreCase);
        if (!updateHero && !updateSiege)
        {
            return;
        }

        var zeroed = existingZeroed ?? new DeploymentSlot(troopKey, 0, center, page);
        if (updateHero)
        {
            battle.Heroes.DroppedSlots[troopKey] = zeroed;
        }
        if (updateSiege)
        {
            battle.AttackBar.DroppedSiegeSlot = zeroed;
        }
    }

    private static async Task DragAttackBarAsync(
        WorkflowContext ctx,
        AttackBarState attackBar,
        int targetPage,
        CancellationToken cancellationToken
    )
    {
        var forward = targetPage == 1;
        await ctx
            .Device.DragAsync(
                forward ? ScreenCatalog.AttackBarDragLastSlotX : ScreenCatalog.AttackBarDragSlot0X,
                ScreenCatalog.AttackBarDragY,
                forward ? ScreenCatalog.AttackBarDragSlot0X : ScreenCatalog.AttackBarDragLastSlotX,
                ScreenCatalog.AttackBarDragY,
                cancellationToken
            )
            .ConfigureAwait(false);
        attackBar.Page = targetPage;
        attackBar.ClearSelection();
        await Vision.DelayAsync(AppConstants.Delay2Ms, cancellationToken).ConfigureAwait(false);
    }

    private static int CompareSlots(DeploymentSlot left, DeploymentSlot right)
    {
        var byPage = left.Page.CompareTo(right.Page);
        return byPage != 0 ? byPage : left.Center.X.CompareTo(right.Center.X);
    }

    private static string FormatAttackBarSummary(IReadOnlyList<DeploymentSlot> slots) =>
        WorkflowEngine.FormatAttackBarSummary(
            slots.Select(slot => (slot.TroopKey, slot.Quantity, slot.Page))
        );

    private static int FindDeploymentSlotIndex(
        List<DeploymentSlot> attackBar,
        string troopKey,
        Point? preferredCenter = null
    )
    {
        var bestIndex = -1;
        var bestDistance = int.MaxValue;
        for (var index = 0; index < attackBar.Count; index++)
        {
            var slot = attackBar[index];
            if (
                slot.Quantity <= 0
                || !string.Equals(slot.TroopKey, troopKey, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            var distance = preferredCenter is null
                ? slot.Center.X
                : Math.Abs(slot.Center.X - preferredCenter.Value.X)
                    + Math.Abs(slot.Center.Y - preferredCenter.Value.Y);
            if (
                bestIndex < 0
                || distance < bestDistance
                || (distance == bestDistance && slot.Center.X < attackBar[bestIndex].Center.X)
            )
            {
                bestIndex = index;
                bestDistance = distance;
            }
        }

        return bestIndex;
    }

    private static void ConsumeDeploymentSlot(
        List<DeploymentSlot> attackBar,
        string troopKey,
        Point preferredCenter
    )
    {
        var index = FindDeploymentSlotIndex(attackBar, troopKey, preferredCenter);
        if (index < 0)
        {
            return;
        }

        var slot = attackBar[index];
        attackBar[index] = slot with { Quantity = slot.Quantity - 1 };
    }

    private static int? ReadTroopQuantity(
        ImageFrame frame,
        Point center,
        IReadOnlyList<MatchResult> amountMarkers,
        CancellationToken cancellationToken,
        out string ocrDetail
    )
    {
        var anchor = FindNearestAmountMarker(center.X, amountMarkers);
        if (anchor is null)
        {
            ocrDetail = "no_amount_marker";
            return null;
        }

        var anchorX = anchor.Center.X;
        var anchorY = anchor.Center.Y;

        var smallRegion = ScreenCatalog.QuantityRegion(anchorX, anchorY, small: true);
        var smallRaw = Reader.ReadRegion(
            frame,
            smallRegion,
            Reader.QuantitySmallTable,
            skipCenterX: anchorX - smallRegion.X,
            cancellationToken: cancellationToken
        );
        var smallQuantity = OcrNumericText.TryParseDigits(smallRaw);
        if (smallQuantity is > 0)
        {
            ocrDetail = $"small='{smallRaw}'";
            return smallQuantity;
        }

        var bigRegion = ScreenCatalog.QuantityRegion(anchorX, anchorY, small: false);
        var bigRaw = Reader.ReadRegion(
            frame,
            bigRegion,
            Reader.QuantityBigTable,
            skipCenterX: anchorX - bigRegion.X,
            cancellationToken: cancellationToken
        );
        var bigQuantity = OcrNumericText.TryParseDigits(bigRaw);
        ocrDetail = $"small='{smallRaw}',big='{bigRaw}',anchor=({anchorX},{anchorY})";
        return bigQuantity is > 0 ? bigQuantity : smallQuantity ?? bigQuantity;
    }

    internal static MatchResult? FindNearestAmountMarker(
        int centerX,
        IReadOnlyList<MatchResult> amountMarkers
    )
    {
        MatchResult? anchor = null;
        var anchorDistance = ScreenCatalog.QuantityMarkerHalfWidth + 1;
        foreach (var marker in amountMarkers)
        {
            var distance = Math.Abs(marker.Center.X - centerX);
            if (distance < anchorDistance)
            {
                anchor = marker;
                anchorDistance = distance;
            }
        }

        return anchor;
    }

    internal static bool AttackBarRefreshComplete(
        string? selectedTroopKey,
        List<DeploymentSlot> scannedBar,
        List<DeploymentSlot> previousBar,
        IReadOnlySet<string> deployedFixedSlots
    )
    {
        static bool HasActiveSlot(List<DeploymentSlot> slots, string troopKey) =>
            slots.Any(slot =>
                slot.Quantity > 0
                && string.Equals(slot.TroopKey, troopKey, StringComparison.OrdinalIgnoreCase)
            );

        if (selectedTroopKey is null)
        {
            return scannedBar.Count > 0;
        }

        var expectSelectedSlot =
            !deployedFixedSlots.Contains(selectedTroopKey)
            && (previousBar.Count == 0 || HasActiveSlot(previousBar, selectedTroopKey));
        return expectSelectedSlot
            ? HasActiveSlot(scannedBar, selectedTroopKey)
            : scannedBar.Count > 0;
    }

    internal static List<DeploymentSlot> MergeRefreshedBar(
        List<DeploymentSlot> previousBar,
        List<DeploymentSlot> refreshedBar,
        IReadOnlySet<string>? deployedFixedSlots = null
    )
    {
        if (refreshedBar.Count == 0)
        {
            return previousBar;
        }

        static bool IsDeployedFixed(string troopKey, IReadOnlySet<string>? deployed) =>
            deployed?.Contains(troopKey) == true
            && AttackBarCatalog.Lookup(troopKey)?.FixedQuantity == true;

        var matchedRefreshed = new bool[refreshedBar.Count];
        var matchedPrevious = new bool[previousBar.Count];
        var shiftsByPreviousIndex = new int?[previousBar.Count];
        var deployedOverrides = new bool[refreshedBar.Count];

        void MatchSlots(bool samePageOnly)
        {
            for (var index = 0; index < previousBar.Count; index++)
            {
                if (matchedPrevious[index])
                {
                    continue;
                }

                var previous = previousBar[index];
                var bestIndex = -1;
                var bestDistance = int.MaxValue;
                for (var candidate = 0; candidate < refreshedBar.Count; candidate++)
                {
                    if (matchedRefreshed[candidate])
                    {
                        continue;
                    }

                    var slot = refreshedBar[candidate];
                    if (
                        samePageOnly != (slot.Page == previous.Page)
                        || !string.Equals(
                            slot.TroopKey,
                            previous.TroopKey,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        continue;
                    }

                    var distance = Math.Abs(slot.Center.X - previous.Center.X);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestIndex = candidate;
                    }
                }

                if (bestIndex < 0)
                {
                    continue;
                }

                matchedPrevious[index] = true;
                matchedRefreshed[bestIndex] = true;
                if (samePageOnly)
                {
                    shiftsByPreviousIndex[index] =
                        refreshedBar[bestIndex].Center.X - previous.Center.X;
                }

                if (
                    previous.Quantity <= 0
                    && AttackBarCatalog.Lookup(previous.TroopKey)?.FixedQuantity == true
                )
                {
                    deployedOverrides[bestIndex] = true;
                }
            }
        }

        MatchSlots(samePageOnly: true);
        MatchSlots(samePageOnly: false);

        var merged = new List<DeploymentSlot>(refreshedBar.Count + previousBar.Count);
        for (var i = 0; i < refreshedBar.Count; i++)
        {
            var slot = refreshedBar[i];
            var isDeployedFixed =
                deployedOverrides[i] || IsDeployedFixed(slot.TroopKey, deployedFixedSlots);
            merged.Add(isDeployedFixed ? slot with { Quantity = 0 } : slot);
        }

        for (var index = 0; index < previousBar.Count; index++)
        {
            if (matchedPrevious[index])
            {
                continue;
            }

            var previous = previousBar[index];
            var shift = 0;
            var bestDistance = int.MaxValue;
            for (var matchedIndex = 0; matchedIndex < previousBar.Count; matchedIndex++)
            {
                if (
                    shiftsByPreviousIndex[matchedIndex] is not { } matchedShift
                    || previousBar[matchedIndex].Page != previous.Page
                )
                {
                    continue;
                }

                var distance = Math.Abs(previousBar[matchedIndex].Center.X - previous.Center.X);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    shift = matchedShift;
                }
            }

            var shiftedX = Math.Clamp(
                previous.Center.X + shift,
                ScreenCatalog.AttackBarRegion.X,
                ScreenCatalog.AttackBarRegion.Right - 1
            );
            var isDeployedFixed = IsDeployedFixed(previous.TroopKey, deployedFixedSlots);
            merged.Add(
                previous with
                {
                    Center = new Point(shiftedX, previous.Center.Y),
                    Quantity = isDeployedFixed ? 0 : previous.Quantity,
                }
            );
        }

        merged.Sort(CompareSlots);
        return merged;
    }
}
