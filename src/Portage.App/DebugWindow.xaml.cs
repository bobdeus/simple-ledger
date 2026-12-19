using System.Windows;
using System.Windows.Threading;
using Portage.App.ViewModels;

namespace Portage.App;

/// <summary>The live debug log, beside the main window rather than owned by it so both can be used at once.</summary>
public partial class DebugWindow : Window
{
    private static readonly TimeSpan DrainEvery = TimeSpan.FromMilliseconds(250);

    // Trimming happens in steps, not on every line, so the text box isn't rebuilt four times a second.
    private const int TrimSlack = 500;

    private readonly DebugLogViewModel _viewModel;
    private readonly DispatcherTimer _drain;
    private int _lineCount;

    public DebugWindow(DebugLogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        _lineCount = viewModel.InitialLines.Count;
        LogBox.Text = viewModel.InitialLines.Count == 0 ? "" : string.Join(Environment.NewLine, viewModel.InitialLines) + Environment.NewLine;
        Loaded += (_, _) => LogBox.ScrollToEnd();
        _drain = new DispatcherTimer(DrainEvery, DispatcherPriority.Background, (_, _) => Drain(), Dispatcher);
        _drain.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _drain.Stop();
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void Drain()
    {
        var lines = _viewModel.TakePending();
        if (lines.Count == 0) return;

        // Follow new lines only while the user is already looking at the end, so scrolling up to read isn't undone.
        var atEnd = LogBox.VerticalOffset + LogBox.ViewportHeight >= LogBox.ExtentHeight - 2;
        LogBox.AppendText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
        _lineCount += lines.Count;

        if (_lineCount > DebugLogViewModel.MaxLines + TrimSlack)
        {
            var text = LogBox.Text;
            var cut = 0;
            for (var drop = _lineCount - DebugLogViewModel.MaxLines; drop > 0 && cut >= 0; drop--)
                cut = text.IndexOf('\n', cut) is var next and >= 0 ? next + 1 : -1;
            if (cut > 0)
            {
                var offset = LogBox.VerticalOffset;
                LogBox.Text = text[cut..];
                _lineCount = DebugLogViewModel.MaxLines;
                if (!atEnd) LogBox.ScrollToVerticalOffset(offset);
            }
        }

        if (atEnd) LogBox.ScrollToEnd();
    }
}
