using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Ledger.App.Controls;

/// <summary>
/// An editable drop-down that filters its items to those containing what was typed (anywhere, ignoring case), so
/// "electric" finds "Utilities:Electric". Up/Down move through the filtered list; Enter or Tab takes the highlighted
/// item or the only remaining match; leaving the box otherwise selects an exact match.
/// The bound list must belong to this control alone: filtering applies to the list's default view.
/// </summary>
public sealed class SearchableComboBox : ComboBox
{
    private TextBox? _editor;
    private bool _updating;

    public SearchableComboBox()
    {
        IsEditable = true;
        IsTextSearchEnabled = false;
        StaysOpenOnEdit = true;
    }

    public override void OnApplyTemplate()
    {
        if (_editor is not null)
        {
            _editor.TextChanged -= OnEditorTextChanged;
        }
        base.OnApplyTemplate();
        _editor = GetTemplateChild("PART_EditableTextBox") as TextBox;
        if (_editor is not null)
        {
            _editor.TextChanged += OnEditorTextChanged;
        }
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        // Up/Down select as they move while the list is open; the filter must survive that.
        if (!_updating && SelectedItem is not null && !IsDropDownOpen)
        {
            ClearFilter();
        }
    }

    protected override void OnDropDownClosed(EventArgs e)
    {
        base.OnDropDownClosed(e);
        if (SelectedItem is not null)
        {
            ClearFilter();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Enter or Tab picks the single remaining match without having to arrow down to it.
        if (e.Key is Key.Enter or Key.Tab && SelectedItem is null && Items.Filter is not null && Items.Count == 1)
        {
            SelectedItem = Items[0];
            IsDropDownOpen = false;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (IsKeyboardFocusWithin)
        {
            return;
        }
        var text = Text?.Trim() ?? "";
        if (SelectedItem is null && text.Length > 0)
        {
            ClearFilter();
            var match = Items.Cast<object>().FirstOrDefault(i => string.Equals(i.ToString(), text, StringComparison.CurrentCultureIgnoreCase));
            if (match is not null)
            {
                SelectedItem = match;
            }
        }
        else
        {
            ClearFilter();
        }
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || _editor is null || !_editor.IsKeyboardFocused)
        {
            return;
        }
        var text = _editor.Text;
        if (SelectedItem is not null && string.Equals(SelectedItem.ToString(), text, StringComparison.CurrentCulture))
        {
            return;
        }

        _updating = true;
        try
        {
            var caret = _editor.CaretIndex;
            if (SelectedItem is not null)
            {
                SelectedItem = null;
            }
            Items.Filter = string.IsNullOrWhiteSpace(text)
                ? null
                : item => item.ToString()?.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase) == true;
            // Opening the drop-down selects all the text (ComboBox does that), so it must happen before the caret is
            // put back; otherwise the next key press replaces what was typed so far.
            IsDropDownOpen = true;
            if (_editor.Text != text)
            {
                _editor.Text = text;
            }
            _editor.Select(Math.Min(caret, text.Length), 0);
        }
        finally
        {
            _updating = false;
        }
    }

    private void ClearFilter()
    {
        if (Items.Filter is not null)
        {
            _updating = true;
            Items.Filter = null;
            _updating = false;
        }
    }
}
