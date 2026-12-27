using Anata.Catalog;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowObstacleTests
{
    public static IEnumerable<object[]> FatalSpecs()
    {
        yield return ["ErrorDialog", ScreenCatalog.ErrorDialog];
        yield return ["UnableToAttackVillage", ScreenCatalog.UnableToAttackVillage];
    }

    public static IEnumerable<object[]> ModalSpecs()
    {
        yield return ["WelcomeBackWindow", ScreenCatalog.WelcomeBackWindow];
        yield return ["ItemsDeliveredWindow", ScreenCatalog.ItemsDeliveredWindow];
        yield return ["OffersWindow", ScreenCatalog.OffersWindow];
        yield return ["ChatWindow", ScreenCatalog.ChatWindow];
        yield return ["RaidWeekendWindow", ScreenCatalog.RaidWeekendWindow];
        yield return ["LeagueOverviewWindow", ScreenCatalog.LeagueOverviewWindow];
        yield return ["BBStarBonusWindow", ScreenCatalog.BBStarBonusWindow];
        yield return ["MainGrayed", ScreenCatalog.MainGrayed];
    }

    [Fact]
    public async Task GemWindow_MatchesAtEarlyPriorityAndClicksTarget()
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(ScreenCatalog.GemWindow);

        Assert.NotNull(matched);
        Assert.Equal("GemWindow", matched.Name);
        Assert.Equal(WorkflowPriority.Early, matched.Priority);
        Assert.Equal(0, delayMs);
        var tap = Assert.Single(harness.Taps);
        WorkflowTestHarness.AssertTappedClickTarget(ScreenCatalog.GemWindow.Click!, tap);
    }

    [Fact]
    public void GemWindow_SecondPattern_MatchesAtEarlyPriority()
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);
        harness.Context.Frame = WorkflowTestHarness.FrameWithPixels(
            (462, 428, 0xA6DA4D),
            (466, 434, 0xE3FB87),
            (472, 445, 0xD6FB76)
        );

        var matched = harness.Engine.MatchRule(harness.Context);

        Assert.NotNull(matched);
        Assert.Equal("GemWindow", matched.Name);
        Assert.Equal(WorkflowPriority.Early, matched.Priority);
    }

    [Fact]
    public void GemWindow_PreemptsAllOtherRules()
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);
        new NetworkHandler().Register(harness.Engine);
        new BattleOptionsHandler(new BattleOptionsState()).Register(harness.Engine);
        new ChestHandler().Register(harness.Engine);
        EndBattleHandler.Register(harness.Engine);
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);

        var matched = harness.Match(
            ScreenCatalog.ErrorDialog,
            ScreenCatalog.NetworkConnection,
            ScreenCatalog.BattleOptionsPopup,
            ScreenCatalog.SnackPackScreen,
            ScreenCatalog.WelcomeBackWindow,
            ScreenCatalog.EndBattlePopup,
            ScreenCatalog.HomeVillageScreen,
            ScreenCatalog.GemWindow
        );

        Assert.NotNull(matched);
        Assert.Equal("GemWindow", matched.Name);
        Assert.Equal(WorkflowPriority.Early, matched.Priority);
    }

    [Theory]
    [MemberData(nameof(FatalSpecs))]
    public void FatalRules_MatchAtFatalPriority(string expectedName, VisionSpec spec)
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);

        var matched = harness.Match(spec);

        Assert.NotNull(matched);
        Assert.Equal(expectedName, matched.Name);
        Assert.Equal(WorkflowPriority.Fatal, matched.Priority);
    }

    [Theory]
    [MemberData(nameof(ModalSpecs))]
    public async Task ModalRules_MatchAndClickConfiguredTarget(string expectedName, VisionSpec spec)
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(spec);

        Assert.NotNull(matched);
        Assert.Equal(expectedName, matched.Name);
        Assert.Equal(WorkflowPriority.Modal, matched.Priority);
        Assert.Equal(0, delayMs);
        var tap = Assert.Single(harness.Taps);
        WorkflowTestHarness.AssertTappedClickTarget(spec.Click!, tap);
    }

    [Fact]
    public void ErrorDialog_PreemptsMainGrayedWhenBothMatch()
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);

        var matched = harness.Match(ScreenCatalog.MainGrayed, ScreenCatalog.ErrorDialog);

        Assert.NotNull(matched);
        Assert.Equal("ErrorDialog", matched.Name);
    }

    [Fact]
    public void SpecificModal_PreemptsMainGrayedWhenBothMatch()
    {
        using var harness = new WorkflowTestHarness();
        ObstacleHandler.Register(harness.Engine);

        var matched = harness.Match(ScreenCatalog.MainGrayed, ScreenCatalog.WelcomeBackWindow);

        Assert.NotNull(matched);
        Assert.Equal("WelcomeBackWindow", matched.Name);
    }
}
