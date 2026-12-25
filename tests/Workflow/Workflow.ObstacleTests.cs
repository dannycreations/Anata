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
        yield return ["RaidWeekend", ScreenCatalog.RaidWeekend];
        yield return ["LeagueOverview", ScreenCatalog.LeagueOverview];
        yield return ["BBStarBonusClaimButton", ScreenCatalog.BBStarBonusClaimButton];
        yield return ["MainGrayed", ScreenCatalog.MainGrayed];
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
