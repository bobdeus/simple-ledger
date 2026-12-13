using System.Collections.Concurrent;

namespace Portage.Core;

/// <summary>
/// One dedicated single-threaded-apartment thread with a work queue. Apartment-threaded COM objects
/// must be created and called on the same STA thread, so every call is funnelled through here.
/// </summary>
internal sealed class StaWorker
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public StaWorker(string name)
    {
        // Background, so a COM call that never returns cannot keep the process alive after the window closes.
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<T> InvokeAsync<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public Task InvokeAsync(Action work) => InvokeAsync(() => { work(); return true; });

    /// <summary>
    /// Lets queued work finish and stops the thread, waiting at most <paramref name="timeout"/>. Returns false when
    /// the thread is still busy (a COM call that hangs); it is then abandoned.
    /// </summary>
    public bool Stop(TimeSpan timeout)
    {
        _queue.CompleteAdding();
        return _thread.Join(timeout);
    }

    private void Run()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
            work();
    }
}
