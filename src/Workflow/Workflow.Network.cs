using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class NetworkHandler
{
    private const int ReconnectTimeoutMs = 60_000;
    private const int RecoveryEscalationTimeoutMs = 180_000;
    private const int RecoveryHealthyResetMs = 120_000;

    private Stopwatch? _reconnectingTimer;
    private Stopwatch? _recoveryTimer;
    private Stopwatch? _healthyTimer;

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
        // Clear only the per-disconnect timer on soft/game restart so repeated
        // disconnect timeouts can still escalate to an Android reboot.
        engine.RegisterRestartReset(() => _reconnectingTimer = null);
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

        if (_recoveryTimer is null)
        {
            return;
        }

        _healthyTimer ??= Stopwatch.StartNew();
        if (_healthyTimer.ElapsedMilliseconds >= RecoveryHealthyResetMs)
        {
            _recoveryTimer = null;
            _healthyTimer = null;
        }
    }

    public void Reset()
    {
        _reconnectingTimer = null;
        _recoveryTimer = null;
        _healthyTimer = null;
    }

    private async Task<int> HandleReconnectAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        _healthyTimer = null;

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
        _recoveryTimer ??= Stopwatch.StartNew();
        if (_recoveryTimer.ElapsedMilliseconds >= RecoveryEscalationTimeoutMs)
        {
            ctx.Logger.Warn(
                $"Network recovery failed for {_recoveryTimer.Elapsed.TotalSeconds:0.0}s (limit={RecoveryEscalationTimeoutMs / 1000}s); rebooting Android"
            );
            Reset();
            await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
            ctx.State.Restart = true;
        }
        else
        {
            ctx.Logger.Warn(
                $"Network still disconnected after {ReconnectTimeoutMs / 1000}s elapsed={_recoveryTimer.Elapsed.TotalSeconds:0.0}s/{RecoveryEscalationTimeoutMs / 1000}s; restarting the game"
            );
            await ctx.RestartGameAsync("Network reconnect timed out", cancellationToken)
                .ConfigureAwait(false);
        }

        return 0;
    }
}
