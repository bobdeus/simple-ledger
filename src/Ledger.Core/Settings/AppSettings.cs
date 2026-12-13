using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ledger.Core.Settings;

/// <summary>Machine-level settings, stored in settings.json under the application root.</summary>
public sealed class AppSettings
{
    public string? LastCompanyId { get; set; }

    /// <summary>Where reports are saved as PDF. Null means the default (Documents\Simple Ledger Reports).</summary>
    public string? ReportsFolder { get; set; }
    public SyncSettings Sync { get; set; } = new();
}

public static class SyncSettingsText
{
    public const string NotSetUp = "Cloud sync isn't set up yet.";
}

public enum CredentialMode
{
    /// <summary>A named profile from the user's AWS shared credentials file.</summary>
    Profile,

    /// <summary>An access key id and secret, stored encrypted for the current Windows user.</summary>
    Keys,
}

public sealed class SyncSettings
{
    public const string DefaultKeyPrefix = "simple-ledger/";

    public string BucketName { get; set; } = "";
    public string Region { get; set; } = "us-east-1";
    public string KeyPrefix { get; set; } = DefaultKeyPrefix;
    public CredentialMode CredentialMode { get; set; } = CredentialMode.Profile;
    public string ProfileName { get; set; } = "default";
    public bool AutoSync { get; set; }

    /// <summary>DPAPI-encrypted (current user), base64. Never holds clear text.</summary>
    [JsonInclude]
    public string? EncryptedAccessKeyId { get; private set; }

    /// <summary>DPAPI-encrypted (current user), base64. Never holds clear text.</summary>
    [JsonInclude]
    public string? EncryptedSecretAccessKey { get; private set; }

    [JsonIgnore]
    public bool HasKeys => !string.IsNullOrEmpty(EncryptedAccessKeyId) && !string.IsNullOrEmpty(EncryptedSecretAccessKey);

    [JsonIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BucketName) &&
        !string.IsNullOrWhiteSpace(Region) &&
        (CredentialMode == CredentialMode.Profile ? !string.IsNullOrWhiteSpace(ProfileName) : HasKeys);

    /// <summary>Why sync isn't set up (which setting is blank), or null when it is.</summary>
    [JsonIgnore]
    public string? MissingSettingMessage =>
        string.IsNullOrWhiteSpace(BucketName) ? SyncSettingsText.NotSetUp + " Please fill in the bucket name in sync settings."
        : string.IsNullOrWhiteSpace(Region) ? SyncSettingsText.NotSetUp + " Please fill in the region in sync settings."
        : CredentialMode == CredentialMode.Profile && string.IsNullOrWhiteSpace(ProfileName) ? SyncSettingsText.NotSetUp + " Please fill in the AWS profile name in sync settings."
        : CredentialMode == CredentialMode.Keys && !HasKeys ? SyncSettingsText.NotSetUp + " Please enter the access key ID and secret in sync settings."
        : null;

    /// <summary>The key prefix normalised to end with a single slash (or empty for the bucket root).</summary>
    [JsonIgnore]
    public string NormalizedKeyPrefix => NormalizePrefix(KeyPrefix);

    public void SetKeys(string accessKeyId, string secretAccessKey)
    {
        EncryptedAccessKeyId = Protect(accessKeyId.Trim());
        EncryptedSecretAccessKey = Protect(secretAccessKey.Trim());
    }

    public void ClearKeys()
    {
        EncryptedAccessKeyId = null;
        EncryptedSecretAccessKey = null;
    }

    internal (string AccessKeyId, string SecretAccessKey)? GetKeys()
    {
        if (!HasKeys)
        {
            return null;
        }
        try
        {
            return (Unprotect(EncryptedAccessKeyId!), Unprotect(EncryptedSecretAccessKey!));
        }
        catch (CryptographicException)
        {
            // Encrypted by a different Windows user or machine.
            return null;
        }
    }

    public SyncSettings Clone() => JsonSerializer.Deserialize<SyncSettings>(JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;

    internal static string NormalizePrefix(string? prefix)
    {
        var trimmed = (prefix ?? "").Trim().Trim('/');
        return trimmed.Length == 0 ? "" : trimmed + "/";
    }

    private static readonly byte[] Entropy = "SimpleLedger.Sync"u8.ToArray();

    private static string Protect(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));

    private static string Unprotect(string value) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), Entropy, DataProtectionScope.CurrentUser));
}
