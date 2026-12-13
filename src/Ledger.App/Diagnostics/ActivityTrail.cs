namespace Ledger.App.Diagnostics;

/// <summary>
/// The last few things the user did (screens, dialogs, buttons, sync and import steps), for error reports.
/// Only names of screens and actions are recorded, never anything typed.
/// </summary>
public sealed class ActivityTrail
{
    public const int Capacity = 30;

    private readonly Lock _gate = new();
    private readonly Queue<ActivityEntry> _entries = new();
    private readonly List<string> _dialogs = [];
    private string _screen = "Starting up";
    private string? _lastAction;

    /// <summary>The page on show, plus any dialogs open on top of it.</summary>
    public string Where
    {
        get
        {
            lock (_gate)
            {
                return _dialogs.Count == 0 ? _screen : $"{_screen} > {string.Join(" > ", _dialogs)}";
            }
        }
    }

    public string? LastAction
    {
        get
        {
            lock (_gate)
            {
                return _lastAction;
            }
        }
    }

    public void ScreenShown(string screen)
    {
        lock (_gate)
        {
            _screen = screen;
        }
        Add($"Screen: {screen}");
    }

    public void DialogOpened(string dialog)
    {
        lock (_gate)
        {
            _dialogs.Add(dialog);
        }
        Add($"Dialog opened: {dialog}");
    }

    public void DialogClosed(string dialog)
    {
        lock (_gate)
        {
            var index = _dialogs.LastIndexOf(dialog);
            if (index >= 0)
            {
                _dialogs.RemoveAt(index);
            }
        }
        Add($"Dialog closed: {dialog}");
    }

    /// <summary>A command or step, such as "Clicked SyncNowButton" or "Sync finished: Uploaded".</summary>
    public void Action(string action)
    {
        lock (_gate)
        {
            _lastAction = action;
        }
        Add(action);
    }

    public ActivitySnapshot Capture()
    {
        lock (_gate)
        {
            return new ActivitySnapshot(_dialogs.Count == 0 ? _screen : $"{_screen} > {string.Join(" > ", _dialogs)}", _lastAction, _entries.ToList());
        }
    }

    private void Add(string what)
    {
        lock (_gate)
        {
            _entries.Enqueue(new ActivityEntry(DateTimeOffset.Now, what));
            while (_entries.Count > Capacity)
            {
                _entries.Dequeue();
            }
        }
    }
}

public sealed record ActivityEntry(DateTimeOffset When, string What);

/// <summary>The trail as it stood at the moment something failed.</summary>
public sealed record ActivitySnapshot(string Where, string? LastAction, IReadOnlyList<ActivityEntry> Entries);
