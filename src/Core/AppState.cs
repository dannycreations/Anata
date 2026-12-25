namespace Anata.Core;

internal sealed class AppState
{
    private readonly Lock _pauseGateLock = new();
    private TaskCompletionSource? _resumeGate;
    private bool _paused;

    private volatile bool _runState;
    private volatile bool _restart;

    public bool RunState
    {
        get => _runState;
        set => _runState = value;
    }

    public bool Restart
    {
        get => _restart;
        set => _restart = value;
    }

    public bool CanContinue => RunState && !Restart;

    public bool ShouldStop(CancellationToken cancellationToken) =>
        !CanContinue || cancellationToken.IsCancellationRequested;

    public void Pause()
    {
        lock (_pauseGateLock)
        {
            if (_paused)
            {
                return;
            }

            _paused = true;
            _resumeGate = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
        }
    }

    public void Resume()
    {
        TaskCompletionSource? gate;
        lock (_pauseGateLock)
        {
            if (!_paused)
            {
                return;
            }

            _paused = false;
            gate = _resumeGate;
            _resumeGate = null;
        }

        gate?.TrySetResult();
    }

    public async Task WaitWhilePausedAsync(CancellationToken cancellationToken)
    {
        // Loop rather than recurse: the run may be paused again between
        // the resume signal and this continuation.
        while (true)
        {
            Task? wait;
            lock (_pauseGateLock)
            {
                if (!_paused)
                {
                    return;
                }

                wait = _resumeGate?.Task;
            }

            if (wait is not null)
            {
                await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
