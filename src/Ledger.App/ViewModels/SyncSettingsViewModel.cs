using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Settings;

namespace Ledger.App.ViewModels;

/// <summary>"Cloud backup and sync" settings. Used on the Settings page and in the picker's set-up dialog.</summary>
public sealed partial class SyncSettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action? _saved;

    public SyncSettingsViewModel(AppServices services, Action? saved = null)
    {
        _services = services;
        _saved = saved;
        Load();
    }

    [ObservableProperty]
    public partial string BucketName { get; set; } = "";

    [ObservableProperty]
    public partial string Region { get; set; } = "us-east-1";

    [ObservableProperty]
    public partial string KeyPrefix { get; set; } = SyncSettings.DefaultKeyPrefix;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseProfile))]
    public partial bool UseAccessKeys { get; set; } = true;

    // Only "true" means anything: a radio button bound here may write "false" when it is unchecked, which must not flip the choice back.
    public bool UseProfile
    {
        get => !UseAccessKeys;
        set
        {
            if (value)
            {
                UseAccessKeys = false;
            }
        }
    }

    [ObservableProperty]
    public partial string AccessKeyId { get; set; } = "";

    /// <summary>Set by the view from the password box; never read back into it.</summary>
    public string SecretAccessKey { get; set; } = "";

    [ObservableProperty]
    public partial bool KeysSaved { get; private set; }

    [ObservableProperty]
    public partial string ProfileName { get; set; } = "default";

    [ObservableProperty]
    public partial bool AutoSync { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    public partial bool IsTesting { get; private set; }

    [ObservableProperty]
    public partial string? TestResultText { get; private set; }

    [ObservableProperty]
    public partial bool? TestSucceeded { get; private set; }

    /// <summary>Set when the connection test failed for a real reason (not a blank field), offering "Email this report".</summary>
    [ObservableProperty]
    public partial FailureReport? TestFailure { get; private set; }

    /// <summary>True once anything in the form has been changed since it was last loaded or saved.</summary>
    public bool HasUnsavedChanges { get; private set; }

    private static readonly HashSet<string> NotEdits =
    [
        nameof(IsTesting), nameof(TestResultText), nameof(TestSucceeded), nameof(TestFailure), nameof(SaveMessage), nameof(SaveFailed), nameof(KeysSaved),
    ];

    private bool _loading;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is { } name && !NotEdits.Contains(name))
        {
            HasUnsavedChanges = true;
        }
    }

    /// <summary>The secret box isn't bound, so the view reports typing in it here.</summary>
    public void SecretTyped(string secret)
    {
        SecretAccessKey = secret;
        if (!_loading)
        {
            HasUnsavedChanges = true;
        }
    }

    [ObservableProperty]
    public partial string? SaveMessage { get; private set; }

    [ObservableProperty]
    public partial bool SaveFailed { get; private set; }

    /// <summary>Raised when the form is reloaded, so the view can empty the password box.</summary>
    public event Action? Reloaded;

    public void Load()
    {
        _loading = true;
        var sync = _services.Settings.Load().Sync;
        BucketName = sync.BucketName;
        Region = sync.Region;
        KeyPrefix = sync.KeyPrefix;
        // A fresh set-up starts on "Access key", the option most people will have.
        UseAccessKeys = sync.CredentialMode == CredentialMode.Keys || string.IsNullOrWhiteSpace(sync.BucketName);
        ProfileName = sync.ProfileName;
        AutoSync = sync.AutoSync;
        KeysSaved = sync.HasKeys;
        AccessKeyId = "";
        SecretAccessKey = "";
        Reloaded?.Invoke();
        _loading = false;
        HasUnsavedChanges = false;
    }

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestConnectionAsync()
    {
        TestResultText = "Testing…";
        TestSucceeded = null;
        TestFailure = null;
        _services.Trail.Action("Sync settings: testing the connection");
        IsTesting = true;
        try
        {
            var settings = _services.Settings.Load();
            settings.Sync = Build(settings.Sync);
            var sync = _services.CreateSync(settings);
            if (sync is null)
            {
                TestResultText = settings.Sync.MissingSettingMessage ?? SyncSettingsText.NotSetUp;
                TestSucceeded = false;
                return;
            }
            var result = await Task.Run(() => sync.TestConnectionAsync());
            TestResultText = result.Message;
            TestSucceeded = result.Succeeded;
            if (!result.Succeeded)
            {
                TestFailure = _services.Failure("Sync connection test failed", result.Message, result.Error, "Testing the sync connection");
            }
        }
        finally
        {
            IsTesting = false;
        }
    }

    private bool CanTest() => !IsTesting;

    [RelayCommand]
    public void Save()
    {
        SaveFailed = false;
        if (UseAccessKeys && !KeysSaved && (string.IsNullOrWhiteSpace(AccessKeyId) || string.IsNullOrWhiteSpace(SecretAccessKey)))
        {
            SaveFailed = true;
            SaveMessage = "Please enter both the access key ID and the secret.";
            return;
        }
        if (UseAccessKeys && string.IsNullOrWhiteSpace(AccessKeyId) != string.IsNullOrWhiteSpace(SecretAccessKey))
        {
            SaveFailed = true;
            SaveMessage = "To change the access key, please enter both the key ID and the secret.";
            return;
        }
        try
        {
            _services.Settings.Update(s => s.Sync = Build(s.Sync));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveFailed = true;
            SaveMessage = "The settings couldn't be saved. " + FailureText.ForFile(ex, "the settings file");
            _services.Log.Write("Saving sync settings", ex);
            return;
        }
        Load();
        SaveMessage = "Saved.";
        _saved?.Invoke();
    }

    /// <summary>The settings as typed, keeping the stored keys unless new ones were entered.</summary>
    private SyncSettings Build(SyncSettings current)
    {
        var settings = current.Clone();
        settings.BucketName = BucketName.Trim();
        settings.Region = string.IsNullOrWhiteSpace(Region) ? "us-east-1" : Region.Trim();
        settings.KeyPrefix = KeyPrefix.Trim();
        settings.CredentialMode = UseAccessKeys ? CredentialMode.Keys : CredentialMode.Profile;
        settings.ProfileName = string.IsNullOrWhiteSpace(ProfileName) ? "default" : ProfileName.Trim();
        settings.AutoSync = AutoSync;
        if (UseAccessKeys && !string.IsNullOrWhiteSpace(AccessKeyId) && !string.IsNullOrWhiteSpace(SecretAccessKey))
        {
            settings.SetKeys(AccessKeyId, SecretAccessKey);
        }
        return settings;
    }
}

/// <summary>Cloud set-up from the company picker, before any company is open.</summary>
public sealed partial class SyncSetupViewModel(AppServices services) : DialogViewModel
{
    public override string Title => "Set up cloud backup and sync";
    public override string WindowAutomationId => "SyncSetupWindow";
    public override double DialogWidth => 720;

    public SyncSettingsViewModel Settings { get; } = new(services);

    [RelayCommand]
    private void SaveAndClose()
    {
        Settings.Save();
        if (!Settings.SaveFailed)
        {
            Close(true);
        }
    }
}
