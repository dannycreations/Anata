using Anata.Catalog;
using Anata.Config;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowTests
{
    [Fact]
    public void MatchRule_SelectsLowestPriorityRegardlessOfRegistrationOrder()
    {
        using var harness = new WorkflowTestHarness();
        harness.Engine.Register(
            new("Village", WorkflowPriority.Village, _ => true, (_, _) => Task.FromResult(0))
        );
        harness.Engine.Register(
            new("Modal", WorkflowPriority.Modal, _ => true, (_, _) => Task.FromResult(0))
        );
        harness.Engine.Register(
            new("Fatal", WorkflowPriority.Fatal, _ => true, (_, _) => Task.FromResult(0))
        );

        var matched = harness.Engine.MatchRule(harness.Context);

        Assert.NotNull(matched);
        Assert.Equal("Fatal", matched.Name);
    }

    [Fact]
    public void MatchRule_PreservesRegistrationOrderWithinSamePriority()
    {
        using var harness = new WorkflowTestHarness();
        harness.Engine.Register(
            new("First", WorkflowPriority.Modal, _ => true, (_, _) => Task.FromResult(0))
        );
        harness.Engine.Register(
            new("Second", WorkflowPriority.Modal, _ => true, (_, _) => Task.FromResult(0))
        );

        var matched = harness.Engine.MatchRule(harness.Context);

        Assert.NotNull(matched);
        Assert.Equal("First", matched.Name);
    }

    [Fact]
    public async Task StepAsync_WhenNoRuleMatches_ReturnsNullAndDefaultPollDelay()
    {
        using var harness = new WorkflowTestHarness();
        harness.Engine.Register(
            new("Never", WorkflowPriority.Modal, _ => false, (_, _) => Task.FromResult(0))
        );

        var (matched, delayMs) = await harness.StepAsync();

        Assert.Null(matched);
        Assert.Equal(AppConstants.DelayMs, delayMs);
        Assert.Equal(1, harness.CaptureCount);
    }

    [Fact]
    public void ResetCycleState_AndResetAllForRestart_InvokeScopedResets()
    {
        using var harness = new WorkflowTestHarness();
        var cycleResets = 0;
        var restartResets = 0;
        harness.Engine.RegisterCycleReset(() => cycleResets++);
        harness.Engine.RegisterRestartReset(() => restartResets++);

        harness.Context.BattleEntered = true;
        harness.Context.SurrenderRequested = true;
        harness.Context.PendingReturnHomeConfirm = true;
        harness.Context.AwaitingMainScreenAfterEndBattle = true;

        harness.Engine.ResetCycleState();
        Assert.Equal(1, cycleResets);
        Assert.Equal(0, restartResets);
        Assert.True(harness.Context.BattleEntered);

        harness.Engine.ResetAllForRestart(harness.Context);
        Assert.Equal(2, cycleResets);
        Assert.Equal(1, restartResets);
        Assert.False(harness.Context.BattleEntered);
        Assert.False(harness.Context.SurrenderRequested);
        Assert.False(harness.Context.PendingReturnHomeConfirm);
        Assert.False(harness.Context.AwaitingMainScreenAfterEndBattle);
    }

    [Fact]
    public async Task RunLoopAsync_ResetsStateOnRestartFlagAndStopsWhenDone()
    {
        using var harness = new WorkflowTestHarness();
        var restartResets = 0;
        var steps = 0;
        harness.Engine.RegisterRestartReset(() => restartResets++);
        harness.Engine.Register(
            new("Tick", WorkflowPriority.Village, _ => true, (_, _) => Task.FromResult(0))
        );
        harness.State.Restart = true;

        await harness.Engine.RunLoopAsync(
            harness.Context,
            () => steps >= 2,
            _ => steps++,
            CancellationToken.None
        );

        Assert.Equal(1, restartResets);
        Assert.False(harness.State.Restart);
        Assert.Equal(2, steps);
    }

    [Fact]
    public Task RunLoopAsync_EarlyTimeout_TriggersRestartReset() =>
        AssertTimeoutResetsAsync(WorkflowPriority.Early);

    [Fact]
    public Task RunLoopAsync_ModalTimeout_TriggersRestartReset() =>
        AssertTimeoutResetsAsync(WorkflowPriority.Modal);

    private static async Task AssertTimeoutResetsAsync(WorkflowPriority priority)
    {
        using var harness = new WorkflowTestHarness();
        var engine = new WorkflowEngine(modalResetTimeoutMs: 40, modalRestartTimeoutMs: 5_000);
        var restartResets = 0;
        var ticks = 0;
        engine.RegisterRestartReset(() => restartResets++);
        engine.Register(new("BlockingRule", priority, _ => true, (_, _) => Task.FromResult(15)));

        await engine.RunLoopAsync(
            harness.Context,
            () => restartResets > 0 || ticks >= 20,
            _ => ticks++,
            CancellationToken.None
        );

        Assert.True(ticks >= 2);
        Assert.Equal(1, restartResets);
    }

    [Fact]
    public async Task RunLoopAsync_ConsecutiveChestTicks_DoNotTriggerModalTimeoutReset()
    {
        using var harness = new WorkflowTestHarness();
        var engine = new WorkflowEngine(modalResetTimeoutMs: 40, modalRestartTimeoutMs: 5_000);
        var restartResets = 0;
        var ticks = 0;
        engine.RegisterRestartReset(() => restartResets++);
        engine.Register(
            new("ChestTick", WorkflowPriority.Chest, _ => true, (_, _) => Task.FromResult(15))
        );

        await engine.RunLoopAsync(
            harness.Context,
            () => ticks >= 6,
            _ => ticks++,
            CancellationToken.None
        );

        Assert.Equal(6, ticks);
        Assert.Equal(0, restartResets);
    }

    [Fact]
    public void UpdateVillageResources_LogsFormattedSummaryAndInvokesCallback()
    {
        using var harness = new WorkflowTestHarness();
        VillageResources? received = null;
        var context = new WorkflowContext(
            harness.Logger,
            harness.Config,
            harness.State,
            harness.Device,
            harness.Vision,
            builderBase: false,
            runOnce: false,
            onVillageResourcesUpdated: resources => received = resources
        );
        var snapshot = new VillageResources(
            Gold: 1_234,
            Elixir: null,
            DarkElixir: 56,
            Gems: 789,
            Builders: (2, 5),
            HasDarkElixir: true
        );

        context.UpdateVillageResources(snapshot);

        Assert.Same(snapshot, received);
        Assert.Contains(harness.Logs, line =>
            line.Contains("Village resources: G=1,234 E=- DE=56 Gems=789 Builders=2/5")
        );
    }

    [Fact]
    public void RecordAttack_InvokesCallbackWithMatchedBaseModeAndClearsOnRestart()
    {
        using var harness = new WorkflowTestHarness();
        MatchMode? receivedMode = null;
        EndBattleResult? receivedReport = null;
        var context = new WorkflowContext(
            harness.Logger,
            harness.Config,
            harness.State,
            harness.Device,
            harness.Vision,
            builderBase: false,
            runOnce: false,
            onAttackLogged: (baseMode, report) =>
            {
                receivedMode = baseMode;
                receivedReport = report;
            }
        );
        var report = new EndBattleResult(
            Gold: 1_331_194,
            Elixir: 1_700_920,
            DarkElixir: 12_194,
            Stars: 1,
            BonusPercent: 94,
            BonusGold: 282_000,
            BonusElixir: 282_000,
            BonusDarkElixir: 1_927
        );

        context.MatchedBaseMode = MatchMode.DeadBase;
        context.LastDamage = 55;
        context.RecordAttack(report);

        Assert.Equal(MatchMode.DeadBase, receivedMode);
        Assert.Same(report, receivedReport);

        harness.Engine.ResetAllForRestart(context);
        Assert.Null(context.MatchedBaseMode);
        Assert.Null(context.LastDamage);
    }

    [Fact]
    public void CompleteCycle_HonorsRunOnceAndRestartFlags()
    {
        var returnedHomeCalls = 0;
        using var harness = new WorkflowTestHarness(runOnce: true, onCycleReturnedHome: () =>
            returnedHomeCalls++
        );

        harness.Context.State.Restart = true;
        harness.Context.CompleteCycle(returnedHome: false);
        Assert.Equal(1, harness.Context.CompletedCycles);
        Assert.Equal(0, returnedHomeCalls);
        Assert.False(harness.Context.SessionComplete);

        harness.Context.State.Restart = false;
        harness.Context.CompleteCycle(returnedHome: true);
        Assert.Equal(2, harness.Context.CompletedCycles);
        Assert.Equal(1, returnedHomeCalls);
        Assert.True(harness.Context.SessionComplete);
    }

    [Fact]
    public void AttackPhase_RespectsPauseAdjustmentAndPrepareTimeout()
    {
        var phase = new AttackPhase(prepareTimeoutMs: 0, battleTimeoutMs: 10_000);
        phase.EnsurePrepareTimerStarted(pausedMs: 0);

        Assert.True(phase.HasTimedOut(pausedMs: 0));
        Assert.True(phase.PrepareTimedOut);
        phase.EnsureBattleTimerStarted(pausedMs: 0);
        Assert.False(phase.IsBattleTimerStarted);

        var battlePhase = new AttackPhase(prepareTimeoutMs: 5000, battleTimeoutMs: 10);
        battlePhase.EnsureBattleTimerStarted(pausedMs: 100);
        Thread.Sleep(25);
        Assert.False(battlePhase.HasTimedOut(pausedMs: 500));
        Assert.True(battlePhase.HasTimedOut(pausedMs: 100));
        Assert.True(battlePhase.BattleTimedOut);
    }

    [Fact]
    public async Task TryActivateBattleSpeedAsync_ReturnsTrueOnlyWhenActivated()
    {
        using var harness = new WorkflowTestHarness();
        var phase = new AttackPhase(prepareTimeoutMs: 5000, battleTimeoutMs: 10_000);

        Assert.False(
            await WorkflowEngine.TryActivateBattleSpeedAsync(
                harness.Context,
                phase,
                WorkflowTestHarness.BlankFrame(),
                CancellationToken.None
            )
        );
        Assert.False(phase.IsBattleSpeedActivated);
        Assert.Empty(harness.Taps);

        var speedFrame = WorkflowTestHarness.FrameWithSpecs(ScreenCatalog.BattleSpeedButton);
        Assert.True(
            await WorkflowEngine.TryActivateBattleSpeedAsync(
                harness.Context,
                phase,
                speedFrame,
                CancellationToken.None
            )
        );
        Assert.True(phase.IsBattleSpeedActivated);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BattleSpeedButton.Click!,
            Assert.Single(harness.Taps)
        );

        Assert.False(
            await WorkflowEngine.TryActivateBattleSpeedAsync(
                harness.Context,
                phase,
                speedFrame,
                CancellationToken.None
            )
        );
        Assert.Single(harness.Taps);
    }

    [Fact]
    public void FormatAttackBarSummary_FormatsPagesAndSkipsEmptySlots()
    {
        Assert.Equal("empty", WorkflowEngine.FormatAttackBarSummary([]));
        Assert.Equal(
            "empty",
            WorkflowEngine.FormatAttackBarSummary([("Valk", 0, 0), ("Arch", -1, 1)])
        );
        Assert.Equal(
            "10x Valk, 4x Arch (p2)",
            WorkflowEngine.FormatAttackBarSummary([("Valk", 10, 0), ("King", 0, 0), ("Arch", 4, 1)])
        );
    }

    [Theory]
    [InlineData(new bool[0], false, false)]
    [InlineData(new[] { true }, true, false)]
    [InlineData(new[] { false, true }, false, true)]
    [InlineData(new[] { true, true }, true, true)]
    public void WorkflowContext_ReadsAttackTypeFlagsSafely(
        bool[] attackTypes,
        bool expectedDead,
        bool expectedLive
    )
    {
        using var harness = new WorkflowTestHarness(
            config: new AppConfig { AttackTypeEnable = attackTypes }
        );

        Assert.Equal(expectedDead, harness.Context.DeadBaseActive);
        Assert.Equal(expectedLive, harness.Context.LiveBaseActive);
    }
}
