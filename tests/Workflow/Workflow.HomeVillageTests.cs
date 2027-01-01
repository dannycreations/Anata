using System.Drawing;
using System.Globalization;
using Anata.Catalog;
using Anata.Config;
using Anata.Core;
using Anata.Csv;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowHomeVillageTests
{
    private static void RegisterHomeVillageStack(
        WorkflowTestHarness harness,
        out HomeVillageWorkflow homeVillage,
        out BattleOptionsHandler battleOptions
    )
    {
        battleOptions = new BattleOptionsHandler(new BattleOptionsState());
        homeVillage = new HomeVillageWorkflow(battleOptions);
        battleOptions.Attach(homeVillage);

        new ObstacleHandler().Register(harness.Engine);
        battleOptions.Register(harness.Engine);
        EndBattleHandler.Register(harness.Engine);
        // Register battle/navigation before village screens, and SearchingForOpponents last,
        // because all gameplay rules share WorkflowPriority.Gameplay.
        homeVillage.Register(harness.Engine);
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);
        homeVillage.RegisterWaiting(harness.Engine);
    }

    [Fact]
    public void HomeVillageRules_DoNotMatchInBuilderBaseMode()
    {
        using var harness = new WorkflowTestHarness(builderBase: true);
        RegisterHomeVillageStack(harness, out _, out _);

        Assert.Null(harness.Match(ScreenCatalog.NextButton));
        Assert.Null(harness.Match(ScreenCatalog.EndBattleButton));
        Assert.Null(harness.Match(ScreenCatalog.SearchingForOpponents));
        Assert.Null(harness.Match(ScreenCatalog.ArmyAttackButton));
        Assert.Null(harness.Match(ScreenCatalog.FindMatchButton));
        Assert.Null(harness.Match(ScreenCatalog.FindMatchButtonUnavailable));
    }

    [Fact]
    public async Task NavigationRules_MatchAndTapExpectedButtons()
    {
        using var harness = new WorkflowTestHarness();
        RegisterHomeVillageStack(harness, out _, out _);

        var (find, _) = await harness.StepAsync(ScreenCatalog.FindMatchButton);
        Assert.Equal("FindMatchButton", find?.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.FindMatchButton.Click!,
            harness.Taps[0]
        );

        var (army, _) = await harness.StepAsync(ScreenCatalog.ArmyAttackButton);
        Assert.Equal("ArmyAttackButton", army?.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.ArmyAttackButton.Click!,
            harness.Taps[1]
        );

        Assert.Equal(
            "FindMatchButtonUnavailable",
            harness.Match(ScreenCatalog.FindMatchButtonUnavailable)?.Name
        );
        Assert.Equal(
            "SearchingForOpponents",
            harness.Match(ScreenCatalog.SearchingForOpponents)?.Name
        );
    }

    [Fact]
    public void SearchingForOpponents_YieldsToVillageScreens()
    {
        using var harness = new WorkflowTestHarness();
        RegisterHomeVillageStack(harness, out _, out _);

        var home = harness.Match(
            ScreenCatalog.HomeVillageScreen,
            ScreenCatalog.SearchingForOpponents
        );
        Assert.Equal("HomeVillageScreen", home?.Name);
        Assert.Equal(WorkflowPriority.Gameplay, home?.Priority);

        var builderBase = harness.Match(
            ScreenCatalog.BuilderBaseScreen,
            ScreenCatalog.SearchingForOpponents
        );
        Assert.Equal("BuilderBaseScreen", builderBase?.Name);
        Assert.Equal(WorkflowPriority.Gameplay, builderBase?.Priority);

        var searching = harness.Match(ScreenCatalog.SearchingForOpponents);
        Assert.Equal("SearchingForOpponents", searching?.Name);
        Assert.Equal(WorkflowPriority.Gameplay, searching?.Priority);
    }

    [Fact]
    public async Task MidBattleMonitoringOnlyEntry_SurrendersAndCompletesCycleAcrossScreens()
    {
        var returnedHomeCalls = 0;
        var config = new AppConfig
        {
            StopAtkNoLootEnable = false,
            StopAtkNoResources = false,
            StopAtkOneStar = true,
            StopAtkTwoStars = false,
            StopAtkPctHigherEnable = false,
            StopAtkPctNoChangeEnable = false,
        };
        using var harness = new WorkflowTestHarness(
            runOnce: true,
            config: config,
            onCycleReturnedHome: () => returnedHomeCalls++
        );
        RegisterHomeVillageStack(harness, out var homeVillage, out _);

        // Start directly in an active battle (EndBattleButton only, no NextButton) with 1 star won.
        var (battleTick, _) = await harness.StepAsync(
            ScreenCatalog.EndBattleButton,
            ScreenCatalog.BattleStar1
        );
        Assert.Equal("HomeVillageBattle", battleTick?.Name);
        Assert.True(homeVillage.IsBattleActive);
        Assert.True(harness.Context.BattleEntered);
        Assert.True(harness.Context.SurrenderRequested);
        Assert.Empty(harness.Taps);

        // Next tick sees EndBattleButton and clicks surrender.
        var (surrenderTick, _) = await harness.StepAsync(ScreenCatalog.EndBattleButton);
        Assert.Equal("HomeVillageBattle", surrenderTick?.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.EndBattleButton.Click!,
            harness.Taps[0]
        );

        // Confirmation modal preempts EndBattleButton.
        var (confirmTick, _) = await harness.StepAsync(
            ScreenCatalog.EndBattleButton,
            ScreenCatalog.EndBattleOkayButton
        );
        Assert.Equal("EndBattleOkayButton", confirmTick?.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.EndBattleOkayButton.Click!,
            harness.Taps[1]
        );

        // EndBattlePopup preempts battle, resets battle state, and arms return-home completion.
        var (endTick, _) = await harness.StepAsync(
            ScreenCatalog.EndBattleButton,
            ScreenCatalog.EndBattlePopup
        );
        Assert.Equal("EndBattlePopup", endTick?.Name);
        Assert.False(homeVillage.IsBattleActive);
        Assert.True(harness.Context.PendingReturnHomeConfirm);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.EndBattlePopup.Click!,
            harness.Taps[2]
        );

        // Reaching HomeVillageScreen completes the cycle and stops under runOnce.
        var (homeTick, _) = await harness.StepAsync(ScreenCatalog.HomeVillageScreen);
        Assert.Equal("HomeVillageScreen", homeTick?.Name);
        Assert.Equal(1, returnedHomeCalls);
        Assert.True(harness.Context.SessionComplete);
    }

    [Fact]
    public void HomeVillageScouting_PrecedesNavigationAndYieldsToEndBattlePopupAndBattleOptions()
    {
        using var harness = new WorkflowTestHarness();
        RegisterHomeVillageStack(harness, out _, out _);

        Assert.Equal(
            "HomeVillageScouting",
            harness.Match(ScreenCatalog.NextButton, ScreenCatalog.EndBattleButton)?.Name
        );
        Assert.Equal(
            "EndBattlePopup",
            harness.Match(ScreenCatalog.NextButton, ScreenCatalog.EndBattlePopup)?.Name
        );
        Assert.Equal(
            "BattleOptionsPopup",
            harness.Match(ScreenCatalog.EndBattlePopup, ScreenCatalog.BattleOptionsPopup)?.Name
        );

        harness.Context.SurrenderRequested = true;
        Assert.Equal("HomeVillageBattle", harness.Match(ScreenCatalog.NextButton)?.Name);
    }

    [Fact]
    public async Task ResetCycleState_ClearsActiveBattleSoNextButtonScoutsAgain()
    {
        using var harness = new WorkflowTestHarness();
        RegisterHomeVillageStack(harness, out var homeVillage, out _);

        harness.Context.BattleEntered = true;
        harness.Context.SurrenderRequested = false;
        Assert.Equal("HomeVillageScouting", harness.Match(ScreenCatalog.NextButton)?.Name);

        // Enter monitoring-only battle via EndBattleButton.
        Assert.Equal("HomeVillageBattle", harness.Match(ScreenCatalog.EndBattleButton)?.Name);
        await harness.StepAsync(ScreenCatalog.EndBattleButton);
        Assert.True(homeVillage.IsBattleActive);
        Assert.Equal("HomeVillageBattle", harness.Match(ScreenCatalog.NextButton)?.Name);

        harness.Engine.ResetCycleState();
        Assert.False(homeVillage.IsBattleActive);
        Assert.Equal("HomeVillageScouting", harness.Match(ScreenCatalog.NextButton)?.Name);
    }

    [Fact]
    public void MergeRefreshedBar_HeroMovedAcrossPages_DoesNotDuplicatePhantomSlot()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("Giant", 10, new Point(50, 669), Page: 0),
            new("King", 1, new Point(780, 669), Page: 0),
        ];
        List<HomeVillageWorkflow.DeploymentSlot> refreshedBar =
        [
            new("Giant", 10, new Point(50, 669), Page: 0),
            new("Barb", 5, new Point(780, 669), Page: 0),
            new("King", 1, new Point(700, 669), Page: 1),
        ];

        var merged = HomeVillageWorkflow.MergeRefreshedBar(previousBar, refreshedBar);

        var kings = merged.Where(slot => slot.TroopKey == "King").ToArray();
        Assert.Single(kings);
        Assert.Equal(1, kings[0].Page);
        Assert.Equal(700, kings[0].Center.X);
        Assert.Equal(1, kings[0].Quantity);
    }

    [Fact]
    public void MergeRefreshedBar_AlreadyDeployedFixedSlot_StaysZeroWhileUpdatingLocation()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("King", 0, new Point(200, 669), Page: 0),
            new("LogL", 0, new Point(300, 669), Page: 0),
        ];
        List<HomeVillageWorkflow.DeploymentSlot> refreshedBar =
        [
            new("King", 1, new Point(275, 669), Page: 1),
            new("LogL", 1, new Point(375, 669), Page: 0),
        ];
        var deployed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "King", "LogL" };

        var merged = HomeVillageWorkflow.MergeRefreshedBar(previousBar, refreshedBar, deployed);

        var king = Assert.Single(merged, slot => slot.TroopKey == "King");
        Assert.Equal(0, king.Quantity);
        Assert.Equal(1, king.Page);
        Assert.Equal(275, king.Center.X);

        var siege = Assert.Single(merged, slot => slot.TroopKey == "LogL");
        Assert.Equal(0, siege.Quantity);
        Assert.Equal(375, siege.Center.X);
    }

    [Fact]
    public void MergeRefreshedBar_DeployedFixedSlotAbsentFromPreviousBar_StaysZero()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("Giant", 5, new Point(50, 669), Page: 0),
        ];
        List<HomeVillageWorkflow.DeploymentSlot> refreshedBar =
        [
            new("Giant", 5, new Point(50, 669), Page: 0),
            new("Queen", 1, new Point(200, 669), Page: 0),
        ];
        var deployed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Queen" };

        var merged = HomeVillageWorkflow.MergeRefreshedBar(previousBar, refreshedBar, deployed);

        var queen = Assert.Single(merged, slot => slot.TroopKey == "Queen");
        Assert.Equal(0, queen.Quantity);
    }

    [Fact]
    public void MergeRefreshedBar_DepletedTroopReceivingBonusQuantity_KeepsNewQuantity()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("Barb", 0, new Point(50, 669), Page: 0),
        ];
        List<HomeVillageWorkflow.DeploymentSlot> refreshedBar =
        [
            new("Barb", 8, new Point(50, 669), Page: 0),
        ];

        var merged = HomeVillageWorkflow.MergeRefreshedBar(previousBar, refreshedBar);

        var barb = Assert.Single(merged);
        Assert.Equal(8, barb.Quantity);
    }

    [Fact]
    public void MergeRefreshedBar_UnmatchedPreviousSlot_ShiftsAndClampsInsideBar()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("Giant", 10, new Point(700, 669), Page: 0),
            new("King", 1, new Point(820, 669), Page: 0),
        ];
        List<HomeVillageWorkflow.DeploymentSlot> refreshedBar =
        [
            new("Giant", 10, new Point(780, 669), Page: 0),
        ];

        var merged = HomeVillageWorkflow.MergeRefreshedBar(previousBar, refreshedBar);

        var king = Assert.Single(merged, slot => slot.TroopKey == "King");
        Assert.Equal(1, king.Quantity);
        Assert.Equal(ScreenCatalog.AttackBarRegion.Right - 1, king.Center.X);
    }

    [Fact]
    public void MergeRefreshedBar_EmptyRefreshedBar_ReturnsPreviousBar()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("King", 1, new Point(200, 669), Page: 0),
        ];

        var merged = HomeVillageWorkflow.MergeRefreshedBar(previousBar, []);

        Assert.Equal(previousBar, merged);
    }

    [Fact]
    public void AttackBarRefreshComplete_WaitsOnlyForActiveSelectedSlot()
    {
        List<HomeVillageWorkflow.DeploymentSlot> previousBar =
        [
            new("Giant", 10, new Point(50, 669), Page: 0),
            new("King", 1, new Point(200, 669), Page: 0),
        ];
        List<HomeVillageWorkflow.DeploymentSlot> scannedWithoutKing =
        [
            new("Giant", 10, new Point(50, 669), Page: 0),
        ];
        var noneDeployed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kingDeployed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "King" };

        Assert.False(
            HomeVillageWorkflow.AttackBarRefreshComplete(
                "King",
                scannedWithoutKing,
                previousBar,
                noneDeployed
            )
        );
        Assert.True(
            HomeVillageWorkflow.AttackBarRefreshComplete(
                "King",
                scannedWithoutKing,
                previousBar,
                kingDeployed
            )
        );
        Assert.True(
            HomeVillageWorkflow.AttackBarRefreshComplete(
                null,
                scannedWithoutKing,
                previousBar,
                noneDeployed
            )
        );
        Assert.False(
            HomeVillageWorkflow.AttackBarRefreshComplete(null, [], previousBar, noneDeployed)
        );
    }

    [Fact]
    public void FindNearestAmountMarker_RejectsDistantMarkersAndPicksClosestWithinSlot()
    {
        MatchResult[] markers =
        [
            new("Bar_AmountX", new Rectangle(40, 640, 10, 10), 0.9),
            new("Bar_AmountX", new Rectangle(160, 640, 10, 10), 0.9),
            new("Bar_AmountX", new Rectangle(215, 640, 10, 10), 0.9),
        ];

        var near = HomeVillageWorkflow.FindNearestAmountMarker(180, markers);
        Assert.NotNull(near);
        Assert.Equal(165, near.Center.X);

        Assert.Null(HomeVillageWorkflow.FindNearestAmountMarker(105, markers));
        Assert.Null(HomeVillageWorkflow.FindNearestAmountMarker(300, markers));
    }

    [Fact]
    public void ResolveRemainPlan_UsesExplicitRemainRowWhenPresent()
    {
        var remainAction = CsvDropAction.Create("A-C", "10", "0", "REMAIN", "50", "100", "200");
        var script = new CsvAttackScript(
            new Dictionary<string, CsvDropPoint>(),
            [new CsvDropStep(remainAction)],
            new Dictionary<string, int>(),
            [],
            false,
            false,
            false
        );
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>(
            StringComparer.OrdinalIgnoreCase
        )
        {
            ["A"] = [new Point(10, 10)],
        };

        var (action, vectors) = HomeVillageWorkflow.ResolveRemainPlan(
            script,
            dropVectors,
            "TOP-RIGHT"
        );

        Assert.Same(remainAction, action);
        Assert.Same(dropVectors, vectors);
    }

    [Fact]
    public void ResolveRemainPlan_WithoutRemain_ReusesLastOuterTroopDropRow()
    {
        var points = new Dictionary<string, CsvDropPoint>
        {
            ["A"] = new("FRONT-LEFT", 1, 2, "EXT-INT", 0, 0),
            ["B"] = new("FRONT-RIGHT", 1, 2, "EXT-INT", 0, 0),
            ["I"] = new("FRONT-LEFT", 1, -9, "EXT-INT", 0, 0),
        };
        var script = new CsvAttackScript(
            points,
            [
                new CsvDropStep(CsvDropAction.Create("A-B", "1", "4", "Arch", "50", "100", "200")),
                new CsvDropStep(CsvDropAction.Create("I", "1", "2", "ESpell", "0", "0", "0")),
                new CsvDropStep(CsvDropAction.Create("A", "1", "1", "Queen", "0", "0", "0")),
            ],
            new Dictionary<string, int>(),
            [],
            false,
            false,
            false
        );
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>(
            StringComparer.OrdinalIgnoreCase
        )
        {
            ["A"] = [new Point(100, 100)],
            ["B"] = [new Point(200, 100)],
            ["I"] = [new Point(400, 300)],
        };

        var (action, vectors) = HomeVillageWorkflow.ResolveRemainPlan(
            script,
            dropVectors,
            "TOP-RIGHT"
        );

        Assert.Equal("REMAIN", action.Troop);
        Assert.Equal(["A", "B"], action.Vectors);
        Assert.Equal([1], action.Indexes);
        Assert.False(action.TapDelay.Parsed);
        Assert.False(action.SleepAfter.Parsed);
        Assert.Same(dropVectors, vectors);
    }

    [Fact]
    public void ResolveRemainPlan_WithoutRemainOrOuterTroopRows_UsesMainSideOutZoneFallback()
    {
        var script = new CsvAttackScript(
            new Dictionary<string, CsvDropPoint>(),
            [new CsvDropStep(CsvDropAction.Create("A", "1", "1", "King", "0", "0", "0"))],
            new Dictionary<string, int>(),
            [],
            false,
            false,
            false
        );
        var emptyVectors = new Dictionary<string, IReadOnlyList<Point>>(
            StringComparer.OrdinalIgnoreCase
        );

        var (action, vectors) = HomeVillageWorkflow.ResolveRemainPlan(
            script,
            emptyVectors,
            "TOP-RIGHT"
        );

        Assert.Equal("REMAIN", action.Troop);
        var vectorLabel = Assert.Single(action.Vectors);
        Assert.Equal([26, 51, 76], action.Indexes);
        Assert.True(vectors.TryGetValue(vectorLabel, out var points));
        Assert.Equal(101, points.Count);
    }

    [Fact]
    public void ResolveRemainingDropTargets_SplitsFullQuantityAcrossVectors()
    {
        var action = CsvDropAction.Create("A-C-E-G", "10", "49", "COOKIE", "0", "0", "0");
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>
        {
            ["A"] = Enumerable.Range(0, 10).Select(i => new Point(10 + i, 10)).ToArray(),
            ["C"] = Enumerable.Range(0, 10).Select(i => new Point(20 + i, 20)).ToArray(),
            ["E"] = Enumerable.Range(0, 10).Select(i => new Point(30 + i, 30)).ToArray(),
            ["G"] = Enumerable.Range(0, 10).Select(i => new Point(40 + i, 40)).ToArray(),
        };

        var targets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(action, 49, dropVectors, new Random(1))
            .ToArray();

        Assert.Equal(4, targets.Length);
        Assert.Equal([13, 12, 12, 12], targets.Select(target => target.Quantity));
        Assert.Equal(49, targets.Sum(target => target.Quantity));
        Assert.Equal(["A", "C", "E", "G"], targets.Select(target => target.Label));
    }

    [Fact]
    public void ResolveRemainingDropTargets_SplitsAcrossIndexesAndVectors()
    {
        var action = CsvDropAction.Create("A-B", "1-2", "10", "Valk", "0", "25", "0");
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>
        {
            ["A"] = [new Point(10, 10), new Point(20, 20)],
            ["B"] = [new Point(11, 11), new Point(21, 21)],
        };

        var targets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(action, 10, dropVectors, new Random(1))
            .ToArray();

        Assert.Equal(4, targets.Length);
        Assert.Equal([3, 3, 2, 2], targets.Select(target => target.Quantity));
        Assert.Equal(10, targets.Sum(target => target.Quantity));
        Assert.Equal<int?>(
            [null, 25, null, null],
            targets.Select(target => target.ChangePointDelayMs)
        );
    }

    [Fact]
    public void ResolveRemainingDropTargets_StopsAtTotalQuantityAndOmitsTrailingChangeDelay()
    {
        var action = CsvDropAction.Create("A-B", "1-2", "10", "Valk", "0", "25", "0");
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>
        {
            ["A"] = [new Point(10, 10), new Point(20, 20)],
            ["B"] = [new Point(11, 11), new Point(21, 21)],
        };

        Assert.Empty(
            HomeVillageWorkflow.ResolveRemainingDropTargets(action, 0, dropVectors, new Random(1))
        );
        Assert.Empty(
            HomeVillageWorkflow.ResolveRemainingDropTargets(action, -1, dropVectors, new Random(1))
        );

        var twoTargets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(action, 2, dropVectors, new Random(1))
            .ToArray();
        Assert.Equal(2, twoTargets.Length);
        Assert.Equal(["A", "B"], twoTargets.Select(target => target.Label));
        Assert.Equal([1, 1], twoTargets.Select(target => target.Quantity));
        Assert.Equal<int?>([null, null], twoTargets.Select(target => target.ChangePointDelayMs));

        var threeTargets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(action, 3, dropVectors, new Random(1))
            .ToArray();
        Assert.Equal(3, threeTargets.Length);
        Assert.Equal(["A", "B", "A"], threeTargets.Select(target => target.Label));
        Assert.Equal([1, 1, 1], threeTargets.Select(target => target.Quantity));
        Assert.Equal<int?>(
            [null, 25, null],
            threeTargets.Select(target => target.ChangePointDelayMs)
        );
    }

    [Fact]
    public void ResolveRemainingDropTargets_DelayChangeZeroIsZeroAndEmptyUsesFallback()
    {
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>
        {
            ["A"] = [new Point(10, 10), new Point(20, 20)],
            ["B"] = [new Point(11, 11), new Point(21, 21)],
        };

        var zeroAction = CsvDropAction.Create("A-B", "1-2", "10", "Valk", "0", "0", "0");
        var zeroTargets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(zeroAction, 10, dropVectors, new Random(1))
            .ToArray();
        Assert.Equal<int?>(
            [null, 0, null, null],
            zeroTargets.Select(target => target.ChangePointDelayMs)
        );

        var emptyAction = CsvDropAction.Create("A-B", "1-2", "10", "Valk", "0", "", "0");
        var emptyTargets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(emptyAction, 10, dropVectors, new Random(1))
            .ToArray();
        Assert.Null(emptyTargets[0].ChangePointDelayMs);
        var fallbackDelay = emptyTargets[1].ChangePointDelayMs;
        Assert.True(
            fallbackDelay is { } delay && IsTwoDigit(delay),
            $"expected a two-digit fallback delay, got {fallbackDelay?.ToString(CultureInfo.InvariantCulture) ?? "null"}"
        );
        Assert.Null(emptyTargets[2].ChangePointDelayMs);
        Assert.Null(emptyTargets[3].ChangePointDelayMs);
    }

    [Fact]
    public void ResolveRemainingDropTargets_IgnoresMissingVectors()
    {
        var action = CsvDropAction.Create("A-X", "1", "7", "Valk", "0", "0", "0");
        var dropVectors = new Dictionary<string, IReadOnlyList<Point>>
        {
            ["A"] = [new Point(10, 10)],
        };

        var targets = HomeVillageWorkflow
            .ResolveRemainingDropTargets(action, 7, dropVectors, new Random(1))
            .ToArray();

        Assert.Single(targets);
        Assert.Equal("A", targets[0].Label);
        Assert.Equal(7, targets[0].Quantity);
    }

    [Fact]
    public void NextRandomDelayMs_ReturnsTwoDigitValuesWithVariety()
    {
        var random = new Random(42);
        var values = Enumerable
            .Range(0, 200)
            .Select(_ => DropGeometry.NextRandomDelayMs(random))
            .ToArray();

        Assert.All(values, value =>
            Assert.True(IsTwoDigit(value), $"expected a two-digit delay, got {value}")
        );
        Assert.True(values.Distinct().Count() > 10);
    }

    [Fact]
    public void PickDelayOrFallback_ZeroMeansZeroAndEmptyUsesFallback()
    {
        var zeroAction = CsvDropAction.Create("A", "1", "1", "Valk", "0", "0", "0");
        var emptyAction = CsvDropAction.Create("A", "1", "1", "Valk", "", "", "   ");
        var rangeAction = CsvDropAction.Create("A", "1", "1", "Valk", "20-30", "0", "40-50");
        var random = new Random(42);

        Assert.Equal(0, HomeVillageWorkflow.PickDelayOrFallback(zeroAction.TapDelay, random));
        Assert.Equal(
            0,
            HomeVillageWorkflow.PickDelayOrFallback(zeroAction.IndexChangeDelay, random)
        );
        Assert.Equal(0, HomeVillageWorkflow.PickDelayOrFallback(zeroAction.SleepAfter, random));

        var emptyTapDelay = HomeVillageWorkflow.PickDelayOrFallback(emptyAction.TapDelay, random);
        Assert.True(
            IsTwoDigit(emptyTapDelay),
            $"expected a two-digit fallback delay, got {emptyTapDelay}"
        );
        var emptyIndexChangeDelay = HomeVillageWorkflow.PickDelayOrFallback(
            emptyAction.IndexChangeDelay,
            random
        );
        Assert.True(
            IsTwoDigit(emptyIndexChangeDelay),
            $"expected a two-digit fallback delay, got {emptyIndexChangeDelay}"
        );
        var emptySleepAfter = HomeVillageWorkflow.PickDelayOrFallback(
            emptyAction.SleepAfter,
            random
        );
        Assert.True(
            IsTwoDigit(emptySleepAfter),
            $"expected a two-digit fallback delay, got {emptySleepAfter}"
        );

        Assert.InRange(
            HomeVillageWorkflow.PickDelayOrFallback(rangeAction.TapDelay, random),
            20,
            30
        );
        Assert.InRange(
            HomeVillageWorkflow.PickDelayOrFallback(rangeAction.SleepAfter, random),
            40,
            50
        );
    }

    [Fact]
    public void GetRandomRanges_ZeroDisablesAndEmptyUsesFallback()
    {
        var fallback = DropGeometry.RandomPixelRange;
        var points = new Dictionary<string, CsvDropPoint>(StringComparer.OrdinalIgnoreCase)
        {
            ["ZERO"] = new("FRONT-LEFT", 10, 0, "EXT-INT", RandomX: 0, RandomY: 0),
            ["EMPTY"] = new("FRONT-LEFT", 10, 0, "EXT-INT", RandomX: null, RandomY: null),
            ["MIXED_ZERO_EMPTY"] = new("FRONT-LEFT", 10, 0, "EXT-INT", RandomX: 0, RandomY: null),
            ["MIXED_VAL_EMPTY"] = new("FRONT-LEFT", 10, 0, "EXT-INT", RandomX: 2, RandomY: null),
            ["EXPLICIT"] = new("FRONT-LEFT", 10, 0, "EXT-INT", RandomX: 3, RandomY: 5),
            ["TARGET5"] = new(
                "FRONT-LEFT",
                5,
                0,
                "EXT-INT",
                RandomX: 0,
                RandomY: 0,
                BuildingTarget: CsvBuildingTarget.TownHall
            ),
        };

        Assert.Equal((0, 0), HomeVillageWorkflow.GetRandomRanges(points, "ZERO"));
        Assert.Equal((fallback, fallback), HomeVillageWorkflow.GetRandomRanges(points, "EMPTY"));
        Assert.Equal(
            (0, fallback),
            HomeVillageWorkflow.GetRandomRanges(points, "MIXED_ZERO_EMPTY")
        );
        Assert.Equal((2, fallback), HomeVillageWorkflow.GetRandomRanges(points, "MIXED_VAL_EMPTY"));
        Assert.Equal((3, 5), HomeVillageWorkflow.GetRandomRanges(points, "EXPLICIT"));
        Assert.Equal((fallback, fallback), HomeVillageWorkflow.GetRandomRanges(points, "TARGET5"));
        Assert.Equal((fallback, fallback), HomeVillageWorkflow.GetRandomRanges(points, "MISSING"));
    }

    [Fact]
    public void ApplyRandomAndClamp_SymmetricAroundCenterAndRespectsZero()
    {
        var center = DropGeometry.CenterPoint;
        var random = new Random(7);

        Assert.Equal(
            center,
            DropGeometry.HomeVillageEdges.ApplyRandomAndClamp(
                center.X,
                center.Y,
                random,
                rangeX: 0,
                rangeY: 0
            )
        );

        var yOnly = Enumerable
            .Range(0, 100)
            .Select(_ =>
                DropGeometry.HomeVillageEdges.ApplyRandomAndClamp(
                    center.X,
                    center.Y,
                    random,
                    rangeX: 0,
                    rangeY: 4
                )
            )
            .ToArray();
        Assert.All(yOnly, point =>
        {
            Assert.Equal(center.X, point.X);
            Assert.InRange(point.Y, center.Y - 4, center.Y + 4);
        });
        Assert.Contains(yOnly, point => point.Y < center.Y);
        Assert.Contains(yOnly, point => point.Y > center.Y);

        var both = Enumerable
            .Range(0, 100)
            .Select(_ =>
                DropGeometry.HomeVillageEdges.ApplyRandomAndClamp(
                    center.X,
                    center.Y,
                    random,
                    rangeX: 4,
                    rangeY: 4
                )
            )
            .ToArray();
        Assert.All(both, point =>
        {
            Assert.InRange(point.X, center.X - 4, center.X + 4);
            Assert.InRange(point.Y, center.Y - 4, center.Y + 4);
        });
        Assert.Contains(both, point => point.X < center.X);
        Assert.Contains(both, point => point.X > center.X);
        Assert.Contains(both, point => point.Y < center.Y);
        Assert.Contains(both, point => point.Y > center.Y);
    }

    [Fact]
    public void ApplyRandomAndClampDetailed_AndFormatTapCoordinates_ReportsBaseRandomAndClamp()
    {
        var center = DropGeometry.CenterPoint;
        var inside = DropGeometry.HomeVillageEdges.ApplyRandomAndClampDetailed(
            center.X,
            center.Y,
            new Random(1),
            rangeX: 0,
            rangeY: 0
        );
        Assert.Equal(center, inside.Base);
        Assert.Equal(Point.Empty, inside.RandomOffset);
        Assert.Equal(center, inside.Clamp);
        Assert.Equal(
            $"base=({center.X},{center.Y}) random=(0,0) clamp=({center.X},{center.Y})",
            DropGeometry.FormatTapCoordinates(in inside)
        );

        var diagonalOutside = DropGeometry.HomeVillageEdges.ApplyRandomAndClampDetailed(
            215,
            154,
            new Random(1),
            rangeX: 0,
            rangeY: 0
        );
        Assert.Equal(new Point(215, 154), diagonalOutside.Base);
        Assert.Equal(new Point(229, 172), diagonalOutside.Clamp);
        Assert.Equal(
            "base=(215,154) random=(0,0) clamp=(229,172)",
            DropGeometry.FormatTapCoordinates(in diagonalOutside)
        );

        var bottomOutside = DropGeometry.HomeVillageEdges.ApplyRandomAndClampDetailed(
            430,
            620,
            new Random(1),
            rangeX: 0,
            rangeY: 0
        );
        Assert.Equal(new Point(430, 620), bottomOutside.Base);
        Assert.Equal(new Point(430, ScreenCatalog.AttackBarProtectY), bottomOutside.Clamp);
        Assert.Equal(
            "base=(430,620) random=(0,0) clamp=(430,615)",
            DropGeometry.FormatTapCoordinates(in bottomOutside)
        );

        var random = new Random(7);
        var sawClamped = false;
        for (var i = 0; i < 100 && !sawClamped; i++)
        {
            var details = DropGeometry.HomeVillageEdges.ApplyRandomAndClampDetailed(
                430,
                ScreenCatalog.AttackBarProtectY,
                random,
                rangeX: 4,
                rangeY: 4
            );
            var randomized = new Point(
                details.Base.X + details.RandomOffset.X,
                details.Base.Y + details.RandomOffset.Y
            );
            Assert.Equal(DropGeometry.HomeVillageEdges.ClampInside(randomized), details.Clamp);
            if (details.Clamp != randomized)
            {
                sawClamped = true;
                var rx = details.RandomOffset.X.ToString("+#;-#;0", CultureInfo.InvariantCulture);
                var ry = details.RandomOffset.Y.ToString("+#;-#;0", CultureInfo.InvariantCulture);
                Assert.Equal(
                    $"base=(430,615) random=({rx},{ry}) clamp=({details.Clamp.X},{details.Clamp.Y})",
                    DropGeometry.FormatTapCoordinates(in details)
                );
            }
        }

        Assert.True(sawClamped);
    }

    [Fact]
    public void OffsetAndTargetPoints_ApplyOffsetBeforeClampAndKeepInsidePoints()
    {
        var insideTarget = new CsvDropPoint(
            "TOP-LEFT-DOWN",
            Count: 1,
            Offset: 2,
            Direction: "EXT-INT",
            RandomX: 0,
            RandomY: 0,
            BuildingTarget: CsvBuildingTarget.TownHall
        );
        var centerResult = DropGeometry.MakeTargetPoints(
            insideTarget,
            DropGeometry.CenterPoint,
            [],
            MapDiamond.TopLeft,
            new Random(1)
        );
        Assert.Equal(
            [new Point(DropGeometry.CenterPoint.X - 16, DropGeometry.CenterPoint.Y - 16)],
            centerResult
        );

        var unclampedTarget = DropGeometry.MakeTargetPoints(
            insideTarget,
            ScreenCatalog.HVTop,
            [],
            MapDiamond.TopLeft,
            new Random(1),
            clamp: false
        );
        Assert.Equal(
            [new Point(ScreenCatalog.HVTop.X - 16, ScreenCatalog.HVTop.Y - 16)],
            unclampedTarget
        );

        var clampedTarget = DropGeometry.MakeTargetPoints(
            insideTarget,
            ScreenCatalog.HVTop,
            [],
            MapDiamond.TopLeft,
            new Random(1)
        );
        var clampedPoint = Assert.Single(clampedTarget);
        Assert.InRange(clampedPoint.Y, 0, ScreenCatalog.AttackBarProtectY);
        Assert.True(DropGeometry.HomeVillageDiamond.IsInside(clampedPoint.X, clampedPoint.Y));

        var edgeVector = new CsvDropPoint(
            "FRONT-LEFT",
            Count: 10,
            Offset: 2,
            Direction: "EXT-INT",
            RandomX: 4,
            RandomY: 4
        );
        var clampedEdge = DropGeometry.MakePoints(
            edgeVector,
            MapDiamond.BottomRight,
            new Random(7)
        );
        Assert.Equal(10, clampedEdge.Count);
        Assert.All(clampedEdge, point =>
        {
            Assert.InRange(point.X, 0, AppConstants.ScreenWidth - 1);
            Assert.InRange(point.Y, 0, ScreenCatalog.AttackBarProtectY);
            Assert.True(DropGeometry.HomeVillageDiamond.IsInside(point.X, point.Y));
        });

        var unclampedEdge = DropGeometry.MakePoints(
            edgeVector,
            MapDiamond.BottomRight,
            new Random(7),
            clamp: false
        );
        Assert.Equal(10, unclampedEdge.Count);
        var random = new Random(7);
        foreach (var raw in unclampedEdge)
        {
            var resolved = DropGeometry.HomeVillageEdges.ApplyRandomAndClamp(
                raw.X,
                raw.Y,
                random,
                rangeX: 4,
                rangeY: 4
            );
            Assert.InRange(resolved.X, 0, AppConstants.ScreenWidth - 1);
            Assert.InRange(resolved.Y, 0, ScreenCatalog.AttackBarProtectY);
            Assert.True(DropGeometry.HomeVillageDiamond.IsInside(resolved.X, resolved.Y));
        }
    }

    [Fact]
    public void ClampInside_PreservesInsidePointsAndClampsOutsidePoints()
    {
        var inside = new Point(430, 337);
        Assert.Equal(inside, DropGeometry.HomeVillageEdges.ClampInside(inside));

        Point[] outsidePoints =
        [
            new(0, 0),
            new(430, 0),
            new(10, 337),
            new(859, 337),
            new(430, 654),
            new(350, 614),
            new(510, 614),
            new(859, 731),
        ];
        foreach (var outside in outsidePoints)
        {
            var clamped = DropGeometry.HomeVillageEdges.ClampInside(outside);
            Assert.InRange(clamped.X, 0, AppConstants.ScreenWidth - 1);
            Assert.InRange(clamped.Y, 0, ScreenCatalog.AttackBarProtectY);
            Assert.True(DropGeometry.HomeVillageDiamond.IsInside(clamped.X, clamped.Y));
        }
    }

    [Fact]
    public void ApplyRandomAndClamp_AlwaysStaysInsideHomeVillageDiamond()
    {
        var random = new Random(7);
        var edgePoints = new[]
        {
            ScreenCatalog.HVTop,
            ScreenCatalog.HVRight,
            ScreenCatalog.HVLeft,
            DropGeometry.CenterPoint,
        }
            .Concat(DropGeometry.HomeVillageEdges.OutZoneFor(MapDiamond.TopLeft))
            .Concat(DropGeometry.HomeVillageEdges.OutZoneFor(MapDiamond.TopRight));

        foreach (var origin in edgePoints)
        {
            for (var i = 0; i < 20; i++)
            {
                var jittered = DropGeometry.HomeVillageEdges.ApplyRandomAndClamp(
                    origin.X,
                    origin.Y,
                    random
                );
                Assert.InRange(jittered.X, 0, AppConstants.ScreenWidth - 1);
                Assert.InRange(jittered.Y, 0, ScreenCatalog.AttackBarProtectY);
                Assert.True(DropGeometry.HomeVillageDiamond.IsInside(jittered.X, jittered.Y));
            }
        }
    }

    [Fact]
    public void HomeVillageEdges_MatchExternalEdgeInvariants()
    {
        foreach (var quarter in MapDiamond.Quadrants)
        {
            var outZone = DropGeometry.HomeVillageEdges.OutZoneFor(quarter);
            Assert.Equal(101, outZone.Count);
            Assert.All(outZone, point =>
            {
                Assert.InRange(point.X, 0, AppConstants.ScreenWidth - 1);
                Assert.InRange(point.Y, 0, ScreenCatalog.AttackBarProtectY);
            });

            var down = DropGeometry.HomeVillageEdges.HalfLineFor($"{quarter}-DOWN");
            var up = DropGeometry.HomeVillageEdges.HalfLineFor($"{quarter}-UP");
            var full = DropGeometry.HomeVillageEdges.EdgeLineFor(quarter);
            Assert.NotEmpty(down);
            Assert.NotEmpty(up);
            Assert.Equal(full.Count, down.Count + up.Count);
            Assert.All(full, point =>
            {
                Assert.InRange(point.X, 0, AppConstants.ScreenWidth - 1);
                Assert.InRange(point.Y, 0, ScreenCatalog.AttackBarProtectY);
            });
        }
    }

    private static bool IsTwoDigit(int value) =>
        value is >= 0 && value.ToString(CultureInfo.InvariantCulture).Length == 2;
}
