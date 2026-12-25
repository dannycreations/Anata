using Anata.Catalog;
using Anata.Config;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowBattleOptionsTests
{
    [Fact]
    public void DetectPopup_IdentifiesMidBattleFinalAndNone()
    {
        Assert.Null(BattleOptionsHandler.DetectPopup(WorkflowTestHarness.BlankFrame()));
        Assert.Equal(
            BattleOptionsKind.MidBattle,
            BattleOptionsHandler.DetectPopup(
                WorkflowTestHarness.FrameWithSpecs(ScreenCatalog.BattleOptionsPopup)
            )
        );
        Assert.Equal(
            BattleOptionsKind.Final,
            BattleOptionsHandler.DetectPopup(
                WorkflowTestHarness.FrameWithSpecs(ScreenCatalog.BattleOptionsFinalPopup)
            )
        );
    }

    [Fact]
    public void BattleOptionsRules_RespectBattleOptionsMonitoringFlag()
    {
        using var disabled = new WorkflowTestHarness(
            config: new AppConfig { BattleOptionsMonitoring = false }
        );
        new BattleOptionsHandler(new BattleOptionsState()).Register(disabled.Engine);

        Assert.Null(disabled.Match(ScreenCatalog.BattleOptionsPopup));
        Assert.Null(disabled.Match(ScreenCatalog.BattleOptionsFinalPopup));

        using var enabled = new WorkflowTestHarness(
            config: new AppConfig { BattleOptionsMonitoring = true }
        );
        new BattleOptionsHandler(new BattleOptionsState()).Register(enabled.Engine);

        Assert.Equal("BattleOptionsPopup", enabled.Match(ScreenCatalog.BattleOptionsPopup)?.Name);
        Assert.Equal(
            "BattleOptionsFinalPopup",
            enabled.Match(ScreenCatalog.BattleOptionsFinalPopup)?.Name
        );
    }

    [Fact]
    public void BattleOptions_PreemptsEndBattleScene()
    {
        using var harness = new WorkflowTestHarness();
        new BattleOptionsHandler(new BattleOptionsState()).Register(harness.Engine);
        EndBattleHandler.Register(harness.Engine);

        var matched = harness.Match(ScreenCatalog.EndBattleScene, ScreenCatalog.BattleOptionsPopup);

        Assert.NotNull(matched);
        Assert.Equal("BattleOptionsPopup", matched.Name);
        Assert.Equal(WorkflowPriority.BattleOptions, matched.Priority);
    }

    [Fact]
    public async Task MatchesFinalPopup_StampsLastCheckTimestampAndThrottlesFollowUpCapture()
    {
        using var harness = new WorkflowTestHarness();
        var handler = new BattleOptionsHandler(new BattleOptionsState());
        handler.Register(harness.Engine);

        Assert.Null(handler.State.LastCheckTimestamp);
        Assert.Null(harness.Match(ScreenCatalog.EndBattleButton));
        Assert.NotNull(handler.State.LastCheckTimestamp);

        var result = await handler.HandleCurrentFrameAsync(
            harness.Context,
            candidateFrame: null,
            forceCheck: false,
            CancellationToken.None
        );

        Assert.Equal(BattleOptionsOutcome.None, result.Outcome);
        Assert.Equal(0, harness.CaptureCount);
    }

    [Fact]
    public async Task HandleCurrentFrameAsync_WhenMonitoringDisabled_ReturnsNoneWithoutCapture()
    {
        using var harness = new WorkflowTestHarness(
            config: new AppConfig { BattleOptionsMonitoring = false }
        );
        var handler = new BattleOptionsHandler(new BattleOptionsState());

        var result = await handler.HandleCurrentFrameAsync(
            harness.Context,
            candidateFrame: null,
            forceCheck: true,
            CancellationToken.None
        );

        Assert.Equal(BattleOptionsOutcome.None, result.Outcome);
        Assert.Equal(0, harness.CaptureCount);
    }

    [Fact]
    public void CycleReset_ClearsBattleOptionsState()
    {
        using var harness = new WorkflowTestHarness();
        var state = new BattleOptionsState
        {
            LastCheckTimestamp = 123,
            PausedMs = 456,
            MidBattleHandledCount = 2,
            LastHandledAtRefresh = 1,
            FinalOptionsHandled = true,
        };
        new BattleOptionsHandler(state).Register(harness.Engine);

        harness.Engine.ResetCycleState();

        Assert.Null(state.LastCheckTimestamp);
        Assert.Equal(0, state.PausedMs);
        Assert.Equal(0, state.MidBattleHandledCount);
        Assert.Equal(0, state.LastHandledAtRefresh);
        Assert.False(state.FinalOptionsHandled);
    }

    [Fact]
    public void SelectTile_RespectsPriorityAndSkipsFullGoldTile()
    {
        var fullGoldAndWhite = WorkflowTestHarness.FrameWithPixels(
            (161, 238, 0xFDF6A2),
            (161, 260, 0xC53E3E),
            (625, 238, 0xD5E6F2)
        );
        Assert.Equal(
            2,
            BattleOptionsHandler.SelectTile(
                fullGoldAndWhite,
                BattleOptionsKind.MidBattle,
                new Random(1)
            )
        );

        var thumbBeatsGold = WorkflowTestHarness.FrameWithPixels(
            (161, 238, 0xFDF6A2),
            (494, 275, 0xEAAB78)
        );
        Assert.Equal(
            1,
            BattleOptionsHandler.SelectTile(
                thumbBeatsGold,
                BattleOptionsKind.MidBattle,
                new Random(1)
            )
        );
    }

    [Fact]
    public void TileClickRegion_HasPositiveBoundsAndRejectsInvalidIndexes()
    {
        var kinds = new[] { BattleOptionsKind.MidBattle, BattleOptionsKind.Final };

        foreach (var kind in kinds)
        {
            for (var tile = 0; tile < ScreenCatalog.BattleOptionTileCount; tile++)
            {
                var region = BattleOptionsHandler.TileClickRegion(kind, tile);
                var label = $"{kind} tile {tile}";

                Assert.True(region.Width > 0, $"{label} has non-positive width.");
                Assert.True(region.Height > 0, $"{label} has non-positive height.");
                Assert.True(region.Right > region.X, $"{label} has non-positive width.");
                Assert.True(region.Bottom > region.Y, $"{label} has non-positive height.");
            }

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                BattleOptionsHandler.TileClickRegion(kind, -1)
            );
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                BattleOptionsHandler.TileClickRegion(kind, ScreenCatalog.BattleOptionTileCount)
            );
        }
    }
}
