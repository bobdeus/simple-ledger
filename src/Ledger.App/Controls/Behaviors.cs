using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ledger.App.Controls;

/// <summary>Small attached behaviours that keep code out of the views.</summary>
public static class Behaviors
{
    /// <summary>Runs a command when the element loses keyboard focus (used to reformat amounts).</summary>
    public static readonly DependencyProperty LostFocusCommandProperty = DependencyProperty.RegisterAttached(
        "LostFocusCommand", typeof(ICommand), typeof(Behaviors), new PropertyMetadata(null, OnLostFocusCommandChanged));

    public static ICommand? GetLostFocusCommand(DependencyObject element) => (ICommand?)element.GetValue(LostFocusCommandProperty);
    public static void SetLostFocusCommand(DependencyObject element, ICommand? value) => element.SetValue(LostFocusCommandProperty, value);

    private static void OnLostFocusCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UIElement element)
        {
            element.LostKeyboardFocus -= OnLostFocus;
            if (e.NewValue is not null)
            {
                element.LostKeyboardFocus += OnLostFocus;
            }
        }
    }

    private static void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DependencyObject d && GetLostFocusCommand(d) is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    /// <summary>When the bound automation id changes, focuses the descendant with that id.</summary>
    public static readonly DependencyProperty FocusTargetProperty = DependencyProperty.RegisterAttached(
        "FocusTarget", typeof(string), typeof(Behaviors), new PropertyMetadata(null, OnFocusTargetChanged));

    public static string? GetFocusTarget(DependencyObject element) => (string?)element.GetValue(FocusTargetProperty);
    public static void SetFocusTarget(DependencyObject element, string? value) => element.SetValue(FocusTargetProperty, value);

    private static void OnFocusTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is string id && id.Length > 0 && d is FrameworkElement root)
        {
            // Wait for the layout so a just-added line exists before trying to focus it.
            root.Dispatcher.BeginInvoke(() =>
            {
                if (FindById(root, id) is { } target)
                {
                    (target as FrameworkElement)?.BringIntoView();
                    target.Focus();
                    Keyboard.Focus(target);
                }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private static UIElement? FindById(DependencyObject parent, string id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement element && AutomationProperties.GetAutomationId(element) == id)
            {
                return element;
            }
            if (FindById(child, id) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>Double-click or Enter on a data grid row runs a command (open the item).</summary>
    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.RegisterAttached(
        "OpenCommand", typeof(ICommand), typeof(Behaviors), new PropertyMetadata(null, OnOpenCommandChanged));

    public static ICommand? GetOpenCommand(DependencyObject element) => (ICommand?)element.GetValue(OpenCommandProperty);
    public static void SetOpenCommand(DependencyObject element, ICommand? value) => element.SetValue(OpenCommandProperty, value);

    private static void OnOpenCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
        {
            return;
        }
        grid.MouseDoubleClick -= OnGridDoubleClick;
        grid.PreviewKeyDown -= OnGridKeyDown;
        if (e.NewValue is not null)
        {
            grid.MouseDoubleClick += OnGridDoubleClick;
            grid.PreviewKeyDown += OnGridKeyDown;
        }
    }

    private static void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<DataGridRow>(source) is not null)
        {
            Execute((DataGrid)sender);
        }
    }

    private static void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Execute((DataGrid)sender);
            e.Handled = true;
        }
    }

    private static void Execute(DataGrid grid)
    {
        if (GetOpenCommand(grid) is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null and not T)
        {
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return current as T;
    }

    /// <summary>Shows a text block's tooltip only while its text is cut off with an ellipsis.</summary>
    public static readonly DependencyProperty ToolTipOnlyWhenTrimmedProperty = DependencyProperty.RegisterAttached(
        "ToolTipOnlyWhenTrimmed", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnToolTipOnlyWhenTrimmedChanged));

    public static bool GetToolTipOnlyWhenTrimmed(DependencyObject element) => (bool)element.GetValue(ToolTipOnlyWhenTrimmedProperty);
    public static void SetToolTipOnlyWhenTrimmed(DependencyObject element, bool value) => element.SetValue(ToolTipOnlyWhenTrimmedProperty, value);

    private static void OnToolTipOnlyWhenTrimmedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock text)
        {
            text.ToolTipOpening -= OnTrimmedToolTipOpening;
            if (e.NewValue is true)
            {
                text.ToolTipOpening += OnTrimmedToolTipOpening;
            }
        }
    }

    private static void OnTrimmedToolTipOpening(object sender, ToolTipEventArgs e)
    {
        var text = (TextBlock)sender;
        var full = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentCulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, text.Foreground,
            VisualTreeHelper.GetDpi(text).PixelsPerDip);
        // Handling the event cancels the tooltip: the whole text already shows.
        e.Handled = string.IsNullOrEmpty(text.Text) || full.WidthIncludingTrailingWhitespace <= text.ActualWidth;
    }

    /// <summary>A button that opens its context menu on a normal click (the "…" and "New" menus).</summary>
    public static readonly DependencyProperty OpensMenuProperty = DependencyProperty.RegisterAttached(
        "OpensMenu", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnOpensMenuChanged));

    public static bool GetOpensMenu(DependencyObject element) => (bool)element.GetValue(OpensMenuProperty);
    public static void SetOpensMenu(DependencyObject element, bool value) => element.SetValue(OpensMenuProperty, value);

    private static void OnOpensMenuChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Button button)
        {
            button.Click -= OnMenuButtonClick;
            if (e.NewValue is true)
            {
                button.Click += OnMenuButtonClick;
            }
        }
    }

    private static void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.DataContext = button.DataContext;
            menu.IsOpen = true;
        }
    }
}
