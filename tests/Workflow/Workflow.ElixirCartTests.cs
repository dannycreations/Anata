using Anata.Catalog;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowElixirCartTests
{
    [Fact]
    public void RecordCompletedCycle_MarksCartDueEveryFiveCyclesAndSurvivesCycleReset()
    {
        using var harness = new WorkflowTestHarness(builderBase: true);
        var cart = new ElixirCartHandler();
        cart.Register(harness.Engine);

        for (var i = 1; i <= 4; i++)
        {
            cart.RecordCompletedCycle(harness.Logger);
            Assert.False(cart.IsDue);
        }

        cart.RecordCompletedCycle(harness.Logger);
        Assert.True(cart.IsDue);

        harness.Engine.ResetCycleState();
        Assert.True(cart.IsDue);
    }

    [Fact]
    public void ElixirCartRules_DoNotMatchInHomeVillageMode()
    {
        using var harness = new WorkflowTestHarness(builderBase: false);
        var cart = new ElixirCartHandler();
        cart.Register(harness.Engine);

        Assert.Null(
            harness.Match(
                ScreenCatalog.BBElixirCartWindow,
                ScreenCatalog.BBElixirCartCollectButton,
                ScreenCatalog.BBElixirCartCollectButtonUnavailable
            )
        );
    }

    [Fact]
    public async Task CollectButton_PreemptsWindowThenClosesWindowOnNextTick()
    {
        using var harness = new WorkflowTestHarness(builderBase: true);
        var cart = new ElixirCartHandler();
        cart.Register(harness.Engine);

        var (collect, _) = await harness.StepAsync(
            ScreenCatalog.BBElixirCartWindow,
            ScreenCatalog.BBElixirCartCollectButton
        );
        Assert.NotNull(collect);
        Assert.Equal(nameof(ScreenCatalog.BBElixirCartCollectButton), collect.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BBElixirCartCollectButton.Click!,
            harness.Taps[0]
        );

        var (close, _) = await harness.StepAsync(
            ScreenCatalog.BBElixirCartWindow,
            ScreenCatalog.BBElixirCartCollectButton
        );
        Assert.NotNull(close);
        Assert.Equal(nameof(ScreenCatalog.BBElixirCartWindow), close.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BBElixirCartWindow.Click!,
            harness.Taps[1]
        );
    }

    [Fact]
    public async Task CollectButtonUnavailable_AndUnconfirmedWindow_CloseWindow()
    {
        using var harness = new WorkflowTestHarness(builderBase: true);
        var cart = new ElixirCartHandler();
        cart.Register(harness.Engine);

        var (empty, _) = await harness.StepAsync(
            ScreenCatalog.BBElixirCartWindow,
            ScreenCatalog.BBElixirCartCollectButtonUnavailable
        );
        Assert.NotNull(empty);
        Assert.Equal(nameof(ScreenCatalog.BBElixirCartCollectButtonUnavailable), empty.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BBElixirCartWindow.Click!,
            harness.Taps[0]
        );

        var (fallback, _) = await harness.StepAsync(ScreenCatalog.BBElixirCartWindow);
        Assert.NotNull(fallback);
        Assert.Equal(nameof(ScreenCatalog.BBElixirCartWindow), fallback.Name);
        WorkflowTestHarness.AssertTappedClickTarget(
            ScreenCatalog.BBElixirCartWindow.Click!,
            harness.Taps[1]
        );
    }
}
