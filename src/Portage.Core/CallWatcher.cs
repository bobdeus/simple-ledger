using System.Diagnostics;

namespace Portage.Core;

/// <summary>A blocking call into QuickBooks that has not returned yet.</summary>
public sealed record WaitStatus(string Call, DateTimeOffset Started);

/// <summary>One call in flight, as the watcher tracks it.</summary>
internal sealed class ActiveCall(string call)
{
    public WaitStatus Status { get; } = new(call, DateTimeOffset.Now);
    public Stopwatch Elapsed { get; } = Stopwatch.StartNew();

    /// <summary>When, in seconds, the next "still inside" line is due; only the tick touches it.</summary>
    public int NextWaitReport { get; set; } = 10;
}

/// <summary>
/// The calls in flight (several can overlap: an abandoned request may still be running when a new connect starts), and a
/// timer that ticks while there is at least one: first after a second, then every two. Ticks never overlap.
/// </summary>
internal sealed class CallWatcher : IDisposable
{
    private static readonly TimeSpan FirstTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly List<ActiveCall> _active = [];
    private readonly Action<IReadOnlyList<ActiveCall>> _tick;
    private readonly Timer _timer;
    private int _ticking;
    private bool _disposed;

    public CallWatcher(Action<IReadOnlyList<ActiveCall>> tick)
    {
        _tick = tick;
        _timer = new Timer(_ => OnTimer());
    }

    /// <summary>The most recently started call still in flight, or null.</summary>
    public WaitStatus? Current { get { lock (_gate) return _active.Count == 0 ? null : _active[^1].Status; } }

    public ActiveCall Start(string call)
    {
        var active = new ActiveCall(call);
        lock (_gate)
        {
            _active.Add(active);
            if (_active.Count == 1 && !_disposed) _timer.Change(FirstTick, Interval);
        }
        return active;
    }

    public void End(ActiveCall call)
    {
        lock (_gate)
        {
            if (_active.Remove(call) && _active.Count == 0 && !_disposed) _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _timer.Dispose();
    }

    private void OnTimer()
    {
        if (Interlocked.CompareExchange(ref _ticking, 1, 0) != 0) return;
        try
        {
            List<ActiveCall> active;
            lock (_gate)
            {
                if (_disposed || _active.Count == 0) return;
                active = _active.ToList();
            }
            _tick(active);
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
        }
    }
}
