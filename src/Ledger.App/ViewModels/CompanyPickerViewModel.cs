using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;

namespace Ledger.App.ViewModels;

public sealed partial class CompanyTileViewModel(CompanyPickerViewModel picker, CompanyInfo info, int index) : ObservableObject
{
    public string Id => info.Id;
    public string Name => info.Name;
    public string LastChangedText => $"Last changed {Formatting.Friendly(info.LastModified)}";
    public string TileId => $"PickerCompanyTile{index}";
    public string MoreId => $"PickerCompanyTile{index}MoreButton";
    public string RenameId => $"PickerCompanyTile{index}RenameMenuItem";
    public string RemoveId => $"PickerCompanyTile{index}RemoveMenuItem";

    [RelayCommand]
    private Task OpenAsync() => picker.OpenAsync(this);

    [RelayCommand]
    private void Rename() => picker.Rename(this);

    [RelayCommand]
    private void Remove() => picker.Remove(this);
}

/// <summary>"Choose a company".</summary>
public sealed partial class CompanyPickerViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly AppServices _services;

    public CompanyPickerViewModel(ShellViewModel shell)
    {
        _shell = shell;
        _services = shell.Services;
        Reload();
    }

    public ObservableCollection<CompanyTileViewModel> Companies { get; } = [];

    [ObservableProperty]
    public partial bool HasCompanies { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GetFromCloudCommand))]
    public partial bool IsCloudConfigured { get; private set; }

    /// <summary>Files in the Companies folder that couldn't be read, so the user knows something is missing from the list.</summary>
    [ObservableProperty]
    public partial FailureReport? SkippedFiles { get; private set; }

    public void Reload()
    {
        HomeViewModel.Fill(Companies, _services.Store.List().Select((c, i) => new CompanyTileViewModel(this, c, i)));
        HasCompanies = Companies.Count > 0;
        IsCloudConfigured = _services.IsSyncConfigured;
        var skipped = _services.Store.SkippedFiles;
        SkippedFiles = skipped.Count == 0
            ? null
            : _services.Failure("Company files couldn't be read",
                (skipped.Count == 1 ? "1 file in the Companies folder couldn't be read, so it isn't listed here." : $"{skipped.Count} files in the Companies folder couldn't be read, so they aren't listed here.")
                + " It may be damaged or not a Simple Ledger company.",
                new AggregateException("Files left out of the company list: " + string.Join(", ", skipped.Select(f => f.FileName)), skipped.Select(f => f.Error)),
                "Listing companies");
    }

    internal Task OpenAsync(CompanyTileViewModel tile) => _shell.OpenCompanyAsync(tile.Id);

    // A menu opened before the list was reloaded still points at the tile it was built for, which carries the old name.
    private CompanyTileViewModel Current(CompanyTileViewModel tile) => Companies.FirstOrDefault(c => c.Id == tile.Id) ?? tile;

    internal void Rename(CompanyTileViewModel tile)
    {
        tile = Current(tile);
        var prompt = new TextPromptViewModel("Rename company", "New name", "This is the name shown at the top of every screen and on reports.",
            tile.Name, "Rename", "RenameCompanyDialog", name =>
            {
                try
                {
                    _services.Store.Rename(tile.Id, name);
                    return null;
                }
                catch (ValidationException ex)
                {
                    return ex.Message;
                }
                catch (Exception ex) when (FailureText.IsFileProblem(ex))
                {
                    _services.Log.Write("Saving a company name", ex);
                    return FailureText.ForCompanyFile(ex);
                }
            });
        if (_services.Dialogs.ShowDialog(prompt))
        {
            Reload();
        }
    }

    internal void Remove(CompanyTileViewModel tile)
    {
        tile = Current(tile);
        if (!_services.Confirm("Remove this company?",
                $"Remove “{tile.Name}” from this computer? A backup copy is kept in the Backups folder, so it can be brought back if you change your mind.",
                "Remove", dangerous: true))
        {
            return;
        }
        try
        {
            _services.Store.Delete(tile.Id);
        }
        catch (ValidationException ex)
        {
            _services.Notify("Couldn't remove the company", ex.Message, MessageTone.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.NotifyFailure("Couldn't remove the company", FailureText.ForCompanyFile(ex)!, ex, "Removing a company", MessageTone.Error);
        }
        Reload();
    }

    [RelayCommand]
    private Task ImportAsync() => _shell.RunImportWizardAsync();

    [RelayCommand]
    private async Task NewCompanyAsync()
    {
        string? createdId = null;
        var prompt = new TextPromptViewModel("Start a new, empty company", "Company name", "For example: Smith Family Rentals",
            "", "Create", "NewCompanyDialog", name =>
            {
                try
                {
                    createdId = _services.Store.Create(name).Id;
                    return null;
                }
                catch (ValidationException ex)
                {
                    return ex.Message;
                }
                catch (Exception ex) when (FailureText.IsFileProblem(ex))
                {
                    _services.Log.Write("Saving a company name", ex);
                    return FailureText.ForCompanyFile(ex);
                }
            });
        if (_services.Dialogs.ShowDialog(prompt) && createdId is not null)
        {
            await _shell.OpenCompanyAsync(createdId);
        }
    }

    [RelayCommand(CanExecute = nameof(IsCloudConfigured))]
    private async Task GetFromCloudAsync()
    {
        var dialog = new CloudCompaniesViewModel(_services);
        if (_services.Dialogs.ShowDialog(dialog) && dialog.DownloadedCompanyId is { } id)
        {
            await _shell.OpenCompanyAsync(id);
        }
    }

    [RelayCommand]
    private void SetUpCloud()
    {
        _services.Dialogs.ShowDialog(new SyncSetupViewModel(_services));
        Reload();
    }
}
