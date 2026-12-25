using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class NetworkHandler
{
    private const int ReconnectTimeoutMs = 60_000;
    private const int RecoveryWindowMs = 600_000;
    private const int RecoveryEscalationLimit = 3;

    private Stopwatch? _reconnectingTimer;
    private Stopwatch? _recoveryWindow;
    private int _recoveryFailures;

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new ScreenRule(
                "NetworkConnection",
                WorkflowPriority.Network,
                ctx => Vision.MatchPixels(ctx.Frame, ScreenCatalog.NetworkConnection),
                HandleReconnectAsync
            )
        );
        engine.RegisterRestartReset(Reset);
    }

    public void OnAbsent(Logger logger)
    {
        if (_reconnectingTimer is not null)
        {
            logger.Debug(
                $"Network restored elapsed={_reconnectingTimer.Elapsed.TotalSeconds:0.0}s"
            );
            _reconnectingTimer = null;
        }

        if (_recoveryWindow is not null && _recoveryWindow.ElapsedMilliseconds > RecoveryWindowMs)
        {
            _recoveryWindow = null;
            _recoveryFailures = 0;
        }
    }

    public void Reset()
    {
        _reconnectingTimer = null;
        _recoveryWindow = null;
        _recoveryFailures = 0;
    }

    private async Task<int> HandleReconnectAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        if (_reconnectingTimer is null)
        {
            ctx.Logger.Warn(
                $"Network connection lost; waiting up to {ReconnectTimeoutMs / 1000}s for reconnect"
            );
            _reconnectingTimer = Stopwatch.StartNew();
            return WorkflowEngine.PollMs;
        }

        if (_reconnectingTimer.ElapsedMilliseconds <= ReconnectTimeoutMs)
        {
            return WorkflowEngine.PollMs;
        }

        _reconnectingTimer = null;
        if (_recoveryWindow is null || _recoveryWindow.ElapsedMilliseconds > RecoveryWindowMs)
        {
            _recoveryWindow = Stopwatch.StartNew();
            _recoveryFailures = 0;
        }

        _recoveryFailures++;
        if (_recoveryFailures < RecoveryEscalationLimit)
        {
            ctx.Logger.Warn(
                $"Network still disconnected after {ReconnectTimeoutMs / 1000}s failure={_recoveryFailures}/{RecoveryEscalationLimit}; restarting the game"
            );
            await ctx.RestartGameAsync("Network reconnect timed out", cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            ctx.Logger.Warn(
                $"Network recovery failed {RecoveryEscalationLimit} times within {RecoveryWindowMs / 60000}m; rebooting Android"
            );
            _recoveryFailures = 0;
            _recoveryWindow = null;
            await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
            ctx.State.Restart = true;
        }

        return 0;
    }
}
