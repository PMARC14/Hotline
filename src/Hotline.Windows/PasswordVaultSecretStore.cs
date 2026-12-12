using Hotline.Core.Backends;
using Hotline.Core.Diagnostics;
using Windows.Security.Credentials;

namespace Hotline.WindowsInterop;

/// <summary>API keys in Windows Credential Locker (per user, encrypted), never in settings.json.</summary>
internal sealed class PasswordVaultSecretStore(FileLog log) : ISecretStore
{
    private const string Resource = "Hotline";
    private const int ElementNotFound = unchecked((int)0x80070490);
    private readonly PasswordVault _vault = new();

    public string? Get(string key) => TryGet(key, out var value) ? value : null;

    public bool TryGet(string key, out string? value)
    {
        value = null;
        try
        {
            var credential = _vault.Retrieve(Resource, key);
            credential.RetrievePassword();
            value = credential.Password;
            return true;
        }
        catch (Exception ex) when (ex.HResult == ElementNotFound) { return true; } // not found
        catch (Exception ex)
        {
            log.Error("reading API key failed", ex);
            return false;
        }
    }

    public void Set(string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            try { _vault.Remove(_vault.Retrieve(Resource, key)); } catch (Exception) { /* nothing stored */ }
            return;
        }
        // Add replaces an existing credential with the same resource + name, so a failure never loses the old key.
        try { _vault.Add(new PasswordCredential(Resource, key, value)); }
        catch (Exception ex) { log.Error("saving API key failed", ex); throw; }
    }
}
