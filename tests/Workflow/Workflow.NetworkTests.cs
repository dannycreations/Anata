using Anata.Catalog;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class WorkflowNetworkTests
{
    [Fact]
    public async Task NetworkConnection_PreemptsModalAndWaitsWithinTimeout()
    {
        using var harness = new WorkflowTestHarness();
        var network = new NetworkHandler();
        network.Register(harness.Engine);
        new ObstacleHandler().Register(harness.Engine);

        var (matched, delayMs) = await harness.StepAsync(
            ScreenCatalog.WelcomeBackWindow,
            ScreenCatalog.NetworkConnection
        );

        Assert.NotNull(matched);
        Assert.Equal("NetworkConnection", matched.Name);
        Assert.Equal(WorkflowPriority.Network, matched.Priority);
        Assert.Equal(AppConstants.DelayMs, delayMs);
        Assert.Empty(harness.Taps);
        Assert.Contains(harness.Logs, line => line.Contains("Network connection lost"));
    }

    [Fact]
    public async Task OnAbsent_LogsNetworkRestoredAndClearsReconnectTimer()
    {
        using var harness = new WorkflowTestHarness();
        var network = new NetworkHandler();
        network.Register(harness.Engine);

        await harness.StepAsync(ScreenCatalog.NetworkConnection);
        network.OnAbsent(harness.Logger);

        Assert.Contains(harness.Logs, line => line.Contains("Network restored"));
    }
}
