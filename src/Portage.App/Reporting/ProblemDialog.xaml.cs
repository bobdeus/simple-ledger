using System.Windows;

namespace Portage.App.Reporting;

/// <summary>A calm dialog for something unexpected, or for the user's own "Report a problem".</summary>
public partial class ProblemDialog : Window
{
    public ProblemDialog(string heading, string message, ReportActionsViewModel actions)
    {
        InitializeComponent();
        Heading.Text = heading;
        Message.Text = message;
        Actions.DataContext = actions;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
