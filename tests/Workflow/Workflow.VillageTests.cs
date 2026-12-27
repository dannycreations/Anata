using System.Diagnostics;
using Anata.Catalog;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowVillageTests
{
    [Fact]
    public void VillageRules_ExcludeBattleScreensWhenEndBattleButtonMatches()
    {
        using var harness = new WorkflowTestHarness();
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);

        Assert.Null(harness.Match(ScreenCatalog.HomeVillageScreen, ScreenCatalog.EndBattleButton));
        Assert.Null(
            harness.Match(ScreenCatalog.BuilderBaseScreen, ScreenCatalog.BBEndBattleButton)
        );
        Assert.Equal("HomeVillageScreen", harness.Match(ScreenCatalog.HomeVillageScreen)?.Name);
        Assert.Equal("BuilderBaseScreen", harness.Match(ScreenCatalog.BuilderBaseScreen)?.Name);
    }

    [Fact]
    public async Task ReturningHomeAfterEnteredBattle_CompletesCycleAndStopsUnderRunOnce()
    {
        var returnedHomeCalls = 0;
        var cycleResets = 0;
        using var harness = new WorkflowTestHarness(runOnce: true, onCycleReturnedHome: () =>
            returnedHomeCalls++
        );
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);
        harness.Engine.RegisterCycleReset(() => cycleResets++);

        harness.Context.BattleEntered = true;
        harness.Context.PendingReturnHomeConfirm = true;
        harness.Context.SurrenderRequested = true;
        harness.Context.AwaitingMainScreenAfterEndBattle = true;

        var (matched, delayMs) = await harness.StepAsync(ScreenCatalog.HomeVillageScreen);

        Assert.NotNull(matched);
        Assert.Equal("HomeVillageScreen", matched.Name);
        Assert.Equal(0, delayMs);
        Assert.False(harness.Context.BattleEntered);
        Assert.False(harness.Context.PendingReturnHomeConfirm);
        Assert.False(harness.Context.SurrenderRequested);
        Assert.False(harness.Context.AwaitingMainScreenAfterEndBattle);
        Assert.Equal(1, cycleResets);
        Assert.Equal(1, returnedHomeCalls);
        Assert.Equal(1, harness.Context.CompletedCycles);
        Assert.True(harness.Context.SessionComplete);
    }

    [Fact]
    public async Task ReturningHomeWithoutBattleEntered_DoesNotCountCycle()
    {
        var returnedHomeCalls = 0;
        using var harness = new WorkflowTestHarness(runOnce: true, onCycleReturnedHome: () =>
            returnedHomeCalls++
        );
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);

        harness.Context.AwaitingMainScreenAfterEndBattle = true;
        harness.Context.ReturningHomeAfterRun = true;
        harness.Context.TargetBuilderBase = false;

        var (matched, delayMs) = await harness.StepAsync(ScreenCatalog.HomeVillageScreen);

        Assert.NotNull(matched);
        Assert.Equal(0, delayMs);
        Assert.False(harness.Context.AwaitingMainScreenAfterEndBattle);
        Assert.Equal(0, returnedHomeCalls);
        Assert.Equal(0, harness.Context.CompletedCycles);
        Assert.False(harness.Context.SessionComplete);
        Assert.True(harness.Context.ReturningHomeComplete);
    }

    [Fact]
    public void BoatWait_SkipsRetryDuringCooldownThenRetriesAndExhaustsAfterTimeout()
    {
        var village = new VillageHandler(new ElixirCartHandler());
        var startTicks = Stopwatch.GetTimestamp();

        Assert.Equal(BoatWaitResult.Ready, village.CheckBoatWait(startTicks));

        village.MarkBoatTapped(startTicks);
        Assert.Equal(
            BoatWaitResult.Waiting,
            village.CheckBoatWait(startTicks + Stopwatch.Frequency)
        );
        Assert.Equal(
            BoatWaitResult.Waiting,
            village.CheckBoatWait(startTicks + (long)(Stopwatch.Frequency * 9.99))
        );

        Assert.Equal(
            BoatWaitResult.TimedOutRetry,
            village.CheckBoatWait(startTicks + Stopwatch.Frequency * 10)
        );
        Assert.True(village.IsSwitchTimerActive);

        Assert.Equal(
            BoatWaitResult.TimedOutRetry,
            village.RecordSwitchFailure(startTicks + Stopwatch.Frequency * 12)
        );
        Assert.Equal(
            BoatWaitResult.TimedOutRetry,
            village.RecordSwitchFailure(startTicks + (long)(Stopwatch.Frequency * 19.99))
        );
        Assert.Equal(
            BoatWaitResult.Exhausted,
            village.RecordSwitchFailure(startTicks + Stopwatch.Frequency * 20)
        );
        Assert.False(village.IsSwitchTimerActive);
        Assert.Equal(BoatWaitResult.Ready, village.CheckBoatWait(startTicks));
    }

    [Fact]
    public void ClearBoatWait_AndReset_CancelActiveCooldownAndSwitchTimer()
    {
        var village = new VillageHandler(new ElixirCartHandler());
        var startTicks = Stopwatch.GetTimestamp();

        village.MarkBoatTapped(startTicks);
        Assert.Equal(
            BoatWaitResult.TimedOutRetry,
            village.RecordSwitchFailure(startTicks + Stopwatch.Frequency * 6)
        );
        village.ClearBoatWait();
        Assert.False(village.IsSwitchTimerActive);
        Assert.Equal(BoatWaitResult.Ready, village.CheckBoatWait(startTicks));

        village.MarkBoatTapped(startTicks);
        Assert.Equal(
            BoatWaitResult.TimedOutRetry,
            village.RecordSwitchFailure(startTicks + Stopwatch.Frequency * 6)
        );
        village.Reset();
        Assert.False(village.IsSwitchTimerActive);
        Assert.Equal(BoatWaitResult.Ready, village.CheckBoatWait(startTicks));
    }
}
