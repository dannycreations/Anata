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
            "StarBonusWindow",
            ScreenCatalog.StarBonusWindow,
            ScreenCatalog.SnackPackScreen,
        ];
        yield return
        [
            "SnackPackRewardScreen",
            ScreenCatalog.SnackPackRewardScreen,
            ScreenCatalog.SnackPackScreen,
        ];
        yield return
        [
            "TreasureChestRewardScreen",
            ScreenCatalog.TreasureChestRewardScreen,
            ScreenCatalog.TreasureChestScreen,
        ];
        yield return
        [
            "HoggyBankRewardScreen",
            ScreenCatalog.HoggyBankRewardScreen,
            ScreenCatalog.HoggyBankScreen,
        ];
        yield return
        [
            "ClashOfCardRewardScreen",
            ScreenCatalog.ClashOfCardRewardScreen,
            ScreenCatalog.ClashOfCardScreen,
        ];
    }

    public static IEnumerable<object[]> ChestScreens()
    {
        yield return ["SnackPackScreen", ScreenCatalog.SnackPackScreen];
        yield return ["TreasureChestScreen", ScreenCatalog.TreasureChestScreen];
        yield return ["HoggyBankScreen", ScreenCatalog.HoggyBankScreen];
        yield return ["ClashOfCardScreen", ScreenCatalog.ClashOfCardScreen];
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

    [Theory]
    [MemberData(nameof(ChestScreens))]
    public async Task ChestTap_ActivatesWaitRuleUntilRewardOrReset(
        string expectedName,
        VisionSpec chestSpec
    )
    {
        using var harness = new WorkflowTestHarness();
        var chests = new ChestHandler();
        chests.Register(harness.Engine);
        new ObstacleHandler().Register(harness.Engine);

        var (opened, openDelay) = await harness.StepAsync(chestSpec);
        Assert.NotNull(opened);
        Assert.Equal(expectedName, opened.Name);
        Assert.Equal(1000, openDelay);
        Assert.True(chests.IsActive);
        WorkflowTestHarness.AssertTappedClickTarget(chestSpec.Click!, Assert.Single(harness.Taps));

        var (retapped, retapDelay) = await harness.StepAsync(chestSpec);
        Assert.NotNull(retapped);
        Assert.Equal(expectedName, retapped.Name);
        Assert.Equal(1000, retapDelay);
        Assert.Equal(2, harness.Taps.Count);
        WorkflowTestHarness.AssertTappedClickTarget(chestSpec.Click!, harness.Taps[1]);

        harness.Engine.ResetAllForRestart(harness.Context);
        Assert.False(chests.IsActive);
        var afterReset = harness.Match();
        Assert.Null(afterReset);
    }
}
