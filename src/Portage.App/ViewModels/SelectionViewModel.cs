using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Portage.Core;

namespace Portage.App.ViewModels;

/// <summary>Step 2: everything, or a hand-picked set of export types.</summary>
public sealed partial class SelectionViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosing), nameof(HasSelection))]
    private bool _exportEverything = true;

    public SelectionViewModel()
    {
        Groups =
        [
            new ExportGroupViewModel("Lists", ExportCatalogue.Types.Where(t => t.Group == ExportGroup.Lists)),
            new ExportGroupViewModel("Transactions", ExportCatalogue.Types.Where(t => t.Group == ExportGroup.Transactions)),
        ];
        foreach (var option in Groups.SelectMany(g => g.Items))
            option.PropertyChanged += (_, _) => OnPropertyChanged(nameof(HasSelection));
    }

    public IReadOnlyList<ExportGroupViewModel> Groups { get; }

    public bool IsChoosing
    {
        get => !ExportEverything;
        set => ExportEverything = !value;
    }

    public bool HasSelection => SelectedTypes.Count > 0;

    public IReadOnlyList<ExportType> SelectedTypes => ExportEverything
        ? ExportCatalogue.Types
        : Groups.SelectMany(g => g.Items).Where(o => o.IsSelected).Select(o => o.Type).ToList();
}

public sealed partial class ExportGroupViewModel(string title, IEnumerable<ExportType> types) : ObservableObject
{
    public string Title { get; } = title;

    public ObservableCollection<ExportTypeOption> Items { get; } = new(types.Select(t => new ExportTypeOption(t)));

    [RelayCommand]
    private void SelectAll() => SetAll(true);

    [RelayCommand]
    private void SelectNone() => SetAll(false);

    private void SetAll(bool selected)
    {
        foreach (var item in Items) item.IsSelected = selected;
    }
}

public sealed partial class ExportTypeOption(ExportType type) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected = true;

    public ExportType Type { get; } = type;
}
