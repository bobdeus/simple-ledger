using System.Windows;
using System.Windows.Controls;

namespace Portage.App.Reporting;

/// <summary>The report buttons and their status line; DataContext is a <see cref="ReportActionsViewModel"/>.</summary>
public partial class ReportActionsView : UserControl
{
    public static readonly DependencyProperty IdPrefixProperty =
        DependencyProperty.Register(nameof(IdPrefix), typeof(string), typeof(ReportActionsView), new PropertyMetadata(""));

    public static readonly DependencyProperty ShowCopyProperty =
        DependencyProperty.Register(nameof(ShowCopy), typeof(bool), typeof(ReportActionsView), new PropertyMetadata(true));

    public ReportActionsView() => InitializeComponent();

    /// <summary>Prefix for the automation ids, so each placement can be told apart by UI tests.</summary>
    public string IdPrefix
    {
        get => (string)GetValue(IdPrefixProperty);
        set => SetValue(IdPrefixProperty, value);
    }

    public bool ShowCopy
    {
        get => (bool)GetValue(ShowCopyProperty);
        set => SetValue(ShowCopyProperty, value);
    }
}
