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
        yield return ["GoldPassWindow", ScreenCatalog.GoldPassWindow];
        yield return ["ChatWindow", ScreenCatalog.ChatWindow];
        yield return ["RaidWeekendWindow", ScreenCatalog.RaidWeekendWindow];
        yield return ["LeagueOverviewWindow", ScreenCatalog.LeagueOverviewWindow];
        yield return ["StarBonusWindow", ScreenCatalog.StarBonusWindow];
        yield return ["BBStarBonusWindow", ScreenCatalog.BBStarBonusWindow];
    }

    [Fact]
    public async Task GemWindow_MatchesAtModalPriorityAndClicksTarget()
    {
        using var harness = new WorkflowTestHarness();
        new ObstacleHandler().Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(ScreenCatalog.GemWindow);

        Assert.NotNull(matched);
        Assert.Equal("GemWindow", matched.Name);
        Assert.Equal(WorkflowPriority.Modal, matched.Priority);
        Assert.Equal(0, delayMs);
        var tap = Assert.Single(harness.Taps);
        WorkflowTestHarness.AssertTappedClickTarget(ScreenCatalog.GemWindow.Click!, tap);
    }

    [Fact]
    public void GemWindow_SecondPattern_MatchesAtModalPriority()
    {
        using var harness = new WorkflowTestHarness();
        new ObstacleHandler().Register(harness.Engine);
        harness.Context.Frame = WorkflowTestHarness.FrameWithPixels(
            (462, 428, 0xA6DA4D),
            (466, 434, 0xE3FB87),
            (472, 445, 0xD6FB76)
        );

        var matched = harness.Engine.MatchRule(harness.Context);

        Assert.NotNull(matched);
        Assert.Equal("GemWindow", matched.Name);
        Assert.Equal(WorkflowPriority.Modal, matched.Priority);
    }

    [Fact]
    public void GemWindow_PreemptsLaterModalAndLowerPriorityRules_AndYieldsToFatalAndNetwork()
    {
        using var harness = new WorkflowTestHarness();
        new ObstacleHandler().Register(harness.Engine);
        new NetworkHandler().Register(harness.Engine);
        new BattleOptionsHandler(new BattleOptionsState()).Register(harness.Engine);
        new ChestHandler().Register(harness.Engine);
        EndBattleHandler.Register(harness.Engine);
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);

        var matched = harness.Match(
            ScreenCatalog.BattleOptionsPopup,
            ScreenCatalog.SnackPackScreen,
            ScreenCatalog.WelcomeBackWindow,
            ScreenCatalog.GoldPassWindow,
            ScreenCatalog.LiveReplayEndScreen,
            ScreenCatalog.LiveReplayScreen,
            ScreenCatalog.EndBattlePopup,
            ScreenCatalog.HomeVillageScreen,
            ScreenCatalog.GemWindow
        );

        Assert.NotNull(matched);
        Assert.Equal("GemWindow", matched.Name);
        Assert.Equal(WorkflowPriority.Modal, matched.Priority);

        var network = harness.Match(ScreenCatalog.NetworkConnection, ScreenCatalog.GemWindow);
        Assert.Equal("NetworkConnection", network?.Name);
        Assert.Equal(WorkflowPriority.Network, network?.Priority);

        var fatal = harness.Match(
            ScreenCatalog.ErrorDialog,
            ScreenCatalog.NetworkConnection,
            ScreenCatalog.GemWindow
        );
        Assert.Equal("ErrorDialog", fatal?.Name);
        Assert.Equal(WorkflowPriority.Fatal, fatal?.Priority);
    }

    [Theory]
    [MemberData(nameof(FatalSpecs))]
    public void FatalRules_MatchAtFatalPriority(string expectedName, VisionSpec spec)
    {
        using var harness = new WorkflowTestHarness();
        new ObstacleHandler().Register(harness.Engine);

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
        new ObstacleHandler().Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(spec);

        Assert.NotNull(matched);
        Assert.Equal(expectedName, matched.Name);
        Assert.Equal(WorkflowPriority.Modal, matched.Priority);
        Assert.Equal(0, delayMs);
        var tap = Assert.Single(harness.Taps);
        WorkflowTestHarness.AssertTappedClickTarget(spec.Click!, tap);
    }

    [Fact]
    public async Task LiveReplayScreen_MatchesAtLiveReplayPriorityAndWaitsWithoutTapping()
    {
        using var harness = new WorkflowTestHarness();
        new ObstacleHandler().Register(harness.Engine);
        new BattleOptionsHandler(new BattleOptionsState()).Register(harness.Engine);
        EndBattleHandler.Register(harness.Engine);
        new VillageHandler(new ElixirCartHandler()).Register(harness.Engine);

        var (first, firstDelay) = await harness.StepAsync(ScreenCatalog.LiveReplayScreen);
        var (second, secondDelay) = await harness.StepAsync(ScreenCatalog.LiveReplayScreen);

        Assert.Equal("LiveReplayScreen", first?.Name);
        Assert.Equal(WorkflowPriority.LiveReplay, first?.Priority);
        Assert.Equal(AppConstants.DelayMs, firstDelay);
        Assert.Equal("LiveReplayScreen", second?.Name);
        Assert.Equal(AppConstants.DelayMs, secondDelay);
        Assert.Empty(harness.Taps);
        Assert.Single(harness.Logs, line => line.Contains("Live replay in progress; waiting"));

        var preempt = harness.Match(
            ScreenCatalog.HomeVillageScreen,
            ScreenCatalog.EndBattlePopup,
            ScreenCatalog.BattleOptionsPopup,
            ScreenCatalog.LiveReplayScreen
        );
        Assert.Equal("LiveReplayScreen", preempt?.Name);
    }

    [Fact]
    public async Task LiveReplayEndScreen_PreemptsLiveReplayScreenClicksAndResetsTimer()
    {
        using var harness = new WorkflowTestHarness();
        new ObstacleHandler().Register(harness.Engine);

        await harness.StepAsync(ScreenCatalog.LiveReplayScreen);
        var (ended, delayMs) = await harness.StepAsync(
            ScreenCatalog.LiveReplayScreen,
            ScreenCatalog.LiveReplayEndScreen
        );

        Assert.Equal("LiveReplayEndScreen", ended?.Name);
        Assert.Equal(WorkflowPriority.Modal, ended?.Priority);
        Assert.Equal(0, delayMs);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.LiveReplayEndScreen.Click!,
            Assert.Single(harness.Taps)
        );
        Assert.Contains(harness.Logs, line => line.Contains("Live replay ended"));
        Assert.Contains(harness.Logs, line => line.Contains("Closing live replay end screen"));

        await harness.StepAsync(ScreenCatalog.LiveReplayScreen);
        Assert.Equal(
            2,
            harness.Logs.Count(line => line.Contains("Live replay in progress; waiting"))
        );
    }

    [Fact]
    public async Task OnLiveReplayAbsent_AndRestartReset_ClearLiveReplayTimer()
    {
        using var harness = new WorkflowTestHarness();
        var obstacles = new ObstacleHandler();
        obstacles.Register(harness.Engine);

        await harness.StepAsync(ScreenCatalog.LiveReplayScreen);
        obstacles.OnLiveReplayAbsent(harness.Logger);
        obstacles.OnLiveReplayAbsent(harness.Logger);
        Assert.Single(harness.Logs, line => line.Contains("Live replay ended"));

        await harness.StepAsync(ScreenCatalog.LiveReplayScreen);
        harness.Engine.ResetAllForRestart(harness.Context);
        await harness.StepAsync(ScreenCatalog.LiveReplayScreen);

        Assert.Equal(
            3,
            harness.Logs.Count(line => line.Contains("Live replay in progress; waiting"))
        );
    }

    [Fact]
    public async Task RunLoopAsync_ConsecutiveLiveReplayTicks_DoNotTriggerModalTimeoutReset()
    {
        using var harness = new WorkflowTestHarness();
        var engine = new WorkflowEngine(modalResetTimeoutMs: 40, modalRestartTimeoutMs: 5_000);
        var restartResets = 0;
        var ticks = 0;
        engine.RegisterRestartReset(() => restartResets++);
        engine.Register(
            new(
                "LiveReplayTick",
                WorkflowPriority.LiveReplay,
                _ => true,
                (_, _) => Task.FromResult(15)
            )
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
}
