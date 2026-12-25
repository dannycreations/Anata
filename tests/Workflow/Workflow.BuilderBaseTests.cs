using System.Drawing;
using Anata.Android;
using Anata.Catalog;
using Anata.Csv;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowBuilderBaseTests
{
    [Fact]
    public void BuilderBaseRules_DoNotMatchInHomeVillageMode()
    {
        using var harness = new WorkflowTestHarness(builderBase: false);
        new BuilderBaseWorkflow().Register(harness.Engine);

        Assert.Null(harness.Match(ScreenCatalog.BBBattleScreen));
        Assert.Null(harness.Match(ScreenCatalog.BBSecondStage));
        Assert.Null(harness.Match(ScreenCatalog.BBFindNowButton));
        Assert.Null(harness.Match(ScreenCatalog.BBFindNowButtonUnavailable));
    }

    [Fact]
    public async Task BBFindNowButton_MatchesOnlyWhenNotReturningHomeAndClicksTarget()
    {
        using var harness = new WorkflowTestHarness(builderBase: true);
        new BuilderBaseWorkflow().Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(ScreenCatalog.BBFindNowButton);
        Assert.Equal("BBFindNowButton", matched?.Name);
        Assert.Equal(WorkflowEngine.PollMs, delayMs);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BBFindNowButton.Click!,
            Assert.Single(harness.Taps)
        );

        harness.Context.ReturningHomeAfterRun = true;
        Assert.Null(harness.Match(ScreenCatalog.BBFindNowButton));
        Assert.Null(harness.Match(ScreenCatalog.BBFindNowButtonUnavailable));
    }

    [Fact]
    public async Task BBBattleScreen_HandlesSurrenderAndYieldsToEndScreenAndBattleOptions()
    {
        using var harness = new WorkflowTestHarness(builderBase: true);
        new BattleOptionsHandler(new BattleOptionsState()).Register(harness.Engine);
        EndBattleHandler.Register(harness.Engine);
        new BuilderBaseWorkflow().Register(harness.Engine);

        // Without SurrenderRequested, BBEndBattleButton alone does not match BBBattleScreen.
        Assert.Null(harness.Match(ScreenCatalog.BBEndBattleButton));

        // BBSecondStage does not match before stage 1 finishes deploying.
        Assert.Equal(
            "BBBattleScreen",
            harness.Match(ScreenCatalog.BBBattleScreen, ScreenCatalog.BBSecondStage)?.Name
        );

        // When SurrenderRequested is true, BBEndBattleButton matches and clicks surrender.
        harness.Context.SurrenderRequested = true;
        var (surrender, _) = await harness.StepAsync(ScreenCatalog.BBEndBattleButton);
        Assert.Equal("BBBattleScreen", surrender?.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BBEndBattleButton.Click!,
            Assert.Single(harness.Taps)
        );

        // EndBattleOkayButton preempts BBBattleScreen when surrendering.
        Assert.Equal(
            "EndBattleOkayButton",
            harness.Match(ScreenCatalog.BBEndBattleButton, ScreenCatalog.EndBattleOkayButton)?.Name
        );

        // BBEndBattleScene preempts BBBattleScreen, and BattleOptionsPopup preempts BBEndBattleScene.
        Assert.Equal(
            "BBEndBattleScene",
            harness.Match(ScreenCatalog.BBBattleScreen, ScreenCatalog.BBEndBattleScene)?.Name
        );
        Assert.Equal(
            "BattleOptionsPopup",
            harness.Match(ScreenCatalog.BBEndBattleScene, ScreenCatalog.BattleOptionsPopup)?.Name
        );
    }

    [Fact]
    public void SlotX_ComputesRoundedHorizontalSlotPositions()
    {
        Assert.Equal(
            ScreenCatalog.BBDefaultStartSlotX,
            BuilderBaseWorkflow.SlotX(ScreenCatalog.BBDefaultStartSlotX, 0)
        );
        Assert.Equal(100, BuilderBaseWorkflow.SlotX(ScreenCatalog.BBMachineStartSlotX, 0));
        Assert.Equal(553, BuilderBaseWorkflow.SlotX(ScreenCatalog.BBMachineStartSlotX, 6));
        Assert.Equal(629, BuilderBaseWorkflow.SlotX(ScreenCatalog.BBMachineStartSlotX, 7));
    }

    [Fact]
    public void PickDropPoint_StaysWithinSafeBoundsForAllSceneriesAndQuarters()
    {
        var random = new Random(42);
        foreach (var spec in ScreenCatalog.BBSceneries)
        {
            var scenery = BuilderBaseWorkflow.GeometryForTemplate(spec.Template.Key);
            Assert.NotNull(scenery);

            foreach (var quarter in MapDiamond.Quadrants)
            {
                for (var i = 0; i < 100; i++)
                {
                    var point = scenery.Edges.PickDropPoint(quarter, random);

                    Assert.InRange(point.X, 0, AndroidConstants.ScreenWidth - 1);
                    Assert.InRange(point.Y, 0, ScreenCatalog.AttackBarProtectY);
                    Assert.True(scenery.Diamond.IsInside(point.X, point.Y));
                }
            }
        }
    }

    [Fact]
    public void PickDropPoint_SamplesContinuouslyWithinDiamond()
    {
        var scenery = BuilderBaseWorkflow.GeometryForTemplate(ScreenCatalog.BBCaveS1.Template.Key);
        Assert.NotNull(scenery);
        var outZone = scenery.Edges.OutZoneFor(MapDiamond.TopLeft).ToHashSet();
        var random = new Random(42);

        var points = Enumerable
            .Range(0, 200)
            .Select(_ => scenery.Edges.PickDropPoint(MapDiamond.TopLeft, random))
            .ToArray();

        Assert.True(points.Distinct().Count() > 10);
        Assert.Contains(points, point => !outZone.Contains(point));
        Assert.All(points, point => Assert.True(scenery.Diamond.IsInside(point.X, point.Y)));
    }

    [Theory]
    [InlineData("BBCaveS1", "TOP-LEFT")]
    [InlineData("BBCaveS1", "TOP-RIGHT")]
    [InlineData("BBCaveS2", "TOP-LEFT")]
    [InlineData("BBCaveS2", "TOP-RIGHT")]
    [InlineData("BBForestS1", "TOP-LEFT")]
    [InlineData("BBForestS1", "TOP-RIGHT")]
    [InlineData("BBForestS2", "TOP-LEFT")]
    [InlineData("BBForestS2", "TOP-RIGHT")]
    public void PickDropPoint_TopEdges_StayOnOrInsideDiamondEdge(string templateKey, string quarter)
    {
        var scenery = BuilderBaseWorkflow.GeometryForTemplate(templateKey);
        Assert.NotNull(scenery);
        var diamond = scenery.Diamond;
        var (start, end) = diamond.EdgeFor(quarter);
        var (nx, ny) = OutwardNormal(diamond, start, end);

        var random = new Random(7);
        for (var i = 0; i < 100; i++)
        {
            var point = scenery.Edges.PickDropPoint(quarter, random);
            var signedOutward = (point.X - start.X) * nx + (point.Y - start.Y) * ny;
            Assert.True(diamond.IsInside(point.X, point.Y));
            Assert.InRange(signedOutward, -7.0, 1e-9);
        }
    }

    private static (double X, double Y) OutwardNormal(MapDiamond diamond, Point start, Point end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length == 0)
        {
            return (0, 0);
        }

        var centerX = (diamond.Top.X + diamond.Right.X + diamond.Bottom.X + diamond.Left.X) / 4.0;
        var centerY = (diamond.Top.Y + diamond.Right.Y + diamond.Bottom.Y + diamond.Left.Y) / 4.0;
        var nx = -dy / length;
        var ny = dx / length;
        var midX = (start.X + end.X) / 2.0;
        var midY = (start.Y + end.Y) / 2.0;
        if ((midX - centerX) * nx + (midY - centerY) * ny < 0)
        {
            nx = -nx;
            ny = -ny;
        }

        return (nx, ny);
    }
}
