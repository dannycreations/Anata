using System.Diagnostics;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed class NetworkHandler
{
    private Stopwatch? _reconnectingTimer;
    private Stopwatch? _recoveryTimer;
    private Stopwatch? _healthyTimer;

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new(
                nameof(ScreenCatalog.NetworkConnection),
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
        if (_healthyTimer.ElapsedMilliseconds >= AppConstants.Timeout5Ms)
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
                $"Network connection lost; waiting up to {AppConstants.Timeout4Ms / 1000}s for reconnect"
            );
            _reconnectingTimer = Stopwatch.StartNew();
            return AppConstants.DelayMs;
        }

        if (_reconnectingTimer.ElapsedMilliseconds <= AppConstants.Timeout4Ms)
        {
            return AppConstants.DelayMs;
        }

        _reconnectingTimer = null;
        _recoveryTimer ??= Stopwatch.StartNew();
        if (_recoveryTimer.ElapsedMilliseconds >= AppConstants.Timeout5Ms)
        {
            ctx.Logger.Warn(
                $"Network recovery failed for {_recoveryTimer.Elapsed.TotalSeconds:0.0}s (limit={AppConstants.Timeout5Ms / 1000}s); rebooting Android"
            );
            Reset();
            await ctx.RebootAndroidAsync(cancellationToken).ConfigureAwait(false);
            ctx.State.Restart = true;
        }
        else
        {
            ctx.Logger.Warn(
                $"Network still disconnected after {AppConstants.Timeout4Ms / 1000}s elapsed={_recoveryTimer.Elapsed.TotalSeconds:0.0}s/{AppConstants.Timeout5Ms / 1000}s; restarting the game"
            );
            await ctx.RestartGameAsync("Network reconnect timed out", cancellationToken)
                .ConfigureAwait(false);
        }

        return 0;
    }
}
