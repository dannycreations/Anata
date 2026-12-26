using Anata.Catalog;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowChestTests
{
    public static IEnumerable<object[]> RewardPreemptCases()
    {
        yield return
        [
            "StarBonusClaimButton",
            ScreenCatalog.StarBonusClaimButton,
            ScreenCatalog.SnackPackScreen,
        ];
        yield return
        [
            "SnackPackRewardButton",
            ScreenCatalog.SnackPackRewardButton,
            ScreenCatalog.SnackPackScreen,
        ];
        yield return
        [
            "TreasureChestRewardButton",
            ScreenCatalog.TreasureChestRewardButton,
            ScreenCatalog.TreasureChestScreen,
        ];
    }

    [Theory]
    [MemberData(nameof(RewardPreemptCases))]
    public async Task ChestReward_PreemptsChestScreenAndClearsActiveState(
        string expectedName,
        VisionSpec rewardSpec,
        VisionSpec chestSpec
    )
    {
        using var harness = new WorkflowTestHarness();
        var chests = new ChestHandler();
        chests.Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(chestSpec, rewardSpec);

        Assert.NotNull(matched);
        Assert.Equal(expectedName, matched.Name);
        Assert.Equal(WorkflowPriority.Chest, matched.Priority);
        Assert.Equal(0, delayMs);
        Assert.False(chests.IsActive);
        var tap = Assert.Single(harness.Taps);
        WorkflowTestHarness.AssertTappedClickTarget(rewardSpec.Click!, tap);
    }

    [Fact]
    public async Task ChestTap_ActivatesWaitRuleUntilRewardOrReset()
    {
        using var harness = new WorkflowTestHarness();
        var chests = new ChestHandler();
        chests.Register(harness.Engine);
        ObstacleHandler.Register(harness.Engine);

        var (opened, openDelay) = await harness.StepAsync(ScreenCatalog.SnackPackScreen);
        Assert.NotNull(opened);
        Assert.Equal("SnackPackScreen", opened.Name);
        Assert.Equal(500, openDelay);
        Assert.True(chests.IsActive);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.SnackPackScreen.Click!,
            Assert.Single(harness.Taps)
        );

        var (retapped, retapDelay) = await harness.StepAsync(ScreenCatalog.SnackPackScreen);
        Assert.NotNull(retapped);
        Assert.Equal("SnackPackScreen", retapped.Name);
        Assert.Equal(500, retapDelay);
        Assert.Equal(2, harness.Taps.Count);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.SnackPackScreen.Click!,
            harness.Taps[1]
        );

        var (waiting, waitDelay) = await harness.StepAsync(ScreenCatalog.MainGrayed);
        Assert.NotNull(waiting);
        Assert.Equal("ChestActiveWait", waiting.Name);
        Assert.Equal(1000, waitDelay);
        Assert.Equal(2, harness.Taps.Count);

        harness.Engine.ResetAllForRestart(harness.Context);
        Assert.False(chests.IsActive);
        var afterReset = harness.Match();
        Assert.Null(afterReset);
    }
}
