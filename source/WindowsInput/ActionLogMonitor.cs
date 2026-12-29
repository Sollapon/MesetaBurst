using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Meseta.WindowsInput;
// stopRequested completes when the caller has already fixed the session end.
// The cancellation token is for abandoning the worker, not for ordinary finalization.
internal sealed class ActionLogMonitor(ActionLogTail tail)
{
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => ready.Task;

    internal Task RunAsync(Task stopRequested, CancellationToken abandon) => Task.Run(async () =>
    {
        try
        {
            tail.Poll();
            ready.TrySetResult();
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            throw;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        Task<bool> tick = timer.WaitForNextTickAsync(abandon).AsTask();
        while (!stopRequested.IsCompleted)
        {
            await Task.WhenAny(stopRequested, tick).ConfigureAwait(false);
            if (stopRequested.IsCompleted)
                break;
            if (!await tick.ConfigureAwait(false))
                return;
            tail.Poll();
            tick = timer.WaitForNextTickAsync(abandon).AsTask();
        }

        await stopRequested.ConfigureAwait(false);
        var drain = Task.Delay(TimeSpan.FromSeconds(3), abandon);
        while (!drain.IsCompleted)
        {
            await Task.WhenAny(tick, drain).ConfigureAwait(false);
            if (drain.IsCompleted)
                break;
            if (!await tick.ConfigureAwait(false))
                return;
            tail.Poll();
            tick = timer.WaitForNextTickAsync(abandon).AsTask();
        }

        await drain.ConfigureAwait(false);
        tail.Poll();
    });
}
