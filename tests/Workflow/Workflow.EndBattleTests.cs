using Anata.Catalog;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowEndBattleTests
{
    [Fact]
    public void EndBattleOkayButton_MatchesOnlyWhenSurrenderRequested()
    {
        using var harness = new WorkflowTestHarness();
        EndBattleHandler.Register(harness.Engine);

        Assert.Null(harness.Match(ScreenCatalog.EndBattleOkayButton));

        harness.Context.SurrenderRequested = true;
        var matched = harness.Match(ScreenCatalog.EndBattleOkayButton);
        Assert.NotNull(matched);
        Assert.Equal("EndBattleOkayButton", matched.Name);
        Assert.Equal(WorkflowPriority.EndBattle, matched.Priority);
    }

    [Fact]
    public async Task EndBattleOkayButton_WhenSurrenderRequested_TapsOkay()
    {
        using var harness = new WorkflowTestHarness();
        EndBattleHandler.Register(harness.Engine);
        harness.Context.SurrenderRequested = true;

        var (matched, _) = await harness.StepAsync(ScreenCatalog.EndBattleOkayButton);

        Assert.NotNull(matched);
        Assert.Equal("EndBattleOkayButton", matched.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.EndBattleOkayButton.Click!,
            Assert.Single(harness.Taps)
        );
    }

    public static IEnumerable<object[]> EndBattleScenes()
    {
        yield return ["EndBattleScene", ScreenCatalog.EndBattleScene];
        yield return ["BBEndBattleScene", ScreenCatalog.BBEndBattleScene];
    }

    [Theory]
    [MemberData(nameof(EndBattleScenes))]
    public async Task EndBattleScene_SetsPendingReturnHomeOnlyWhenBattleWasEntered(
        string expectedName,
        VisionSpec spec
    )
    {
        using var harness = new WorkflowTestHarness();
        var cycleResets = 0;
        EndBattleHandler.Register(harness.Engine);
        harness.Engine.RegisterCycleReset(() => cycleResets++);

        harness.Context.BattleEntered = false;
        harness.Context.SurrenderRequested = true;
        var (leftover, _) = await harness.StepAsync(spec);
        Assert.NotNull(leftover);
        Assert.Equal(expectedName, leftover.Name);
        Assert.False(harness.Context.PendingReturnHomeConfirm);
        Assert.False(harness.Context.SurrenderRequested);
        Assert.True(harness.Context.AwaitingMainScreenAfterEndBattle);
        Assert.Equal(1, cycleResets);
        WorkflowTestHarness.AssertTappedClickTarget(spec.Click!, Assert.Single(harness.Taps));

        harness.Context.BattleEntered = true;
        harness.Context.AwaitingMainScreenAfterEndBattle = false;
        var (active, _) = await harness.StepAsync(spec);
        Assert.NotNull(active);
        Assert.True(harness.Context.PendingReturnHomeConfirm);
        Assert.True(harness.Context.AwaitingMainScreenAfterEndBattle);
        Assert.Equal(2, cycleResets);
    }
}
