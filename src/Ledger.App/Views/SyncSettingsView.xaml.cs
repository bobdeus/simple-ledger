using System.Windows;
using System.Windows.Controls;
using Ledger.App.ViewModels;

namespace Ledger.App.Views;

public partial class SyncSettingsView : UserControl
{
    public static readonly DependencyProperty ShowSaveButtonProperty =
        DependencyProperty.Register(nameof(ShowSaveButton), typeof(bool), typeof(SyncSettingsView), new PropertyMetadata(true));

    public SyncSettingsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>False in the set-up dialog, whose own button saves and closes.</summary>
    public bool ShowSaveButton
    {
        get => (bool)GetValue(ShowSaveButtonProperty);
        set => SetValue(ShowSaveButtonProperty, value);
    }

    // A PasswordBox can't be bound, so the secret is pushed into the view model here.
    private void OnSecretChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SyncSettingsViewModel vm)
        {
            vm.SecretTyped(SecretBox.Password);
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SyncSettingsViewModel old)
        {
            old.Reloaded -= SecretBox.Clear;
        }
        if (e.NewValue is SyncSettingsViewModel vm)
        {
            vm.Reloaded += SecretBox.Clear;
        }
    }
}
