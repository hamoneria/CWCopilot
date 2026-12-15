using System.Runtime.Versioning;

namespace CWCopilot.Storage.Credentials;

[SupportedOSPlatform("windows")]
public sealed class WindowsCredentialManagerAiStore : IAiCredentialStore
{
    private readonly WindowsCredentialManagerStore _store;

    public WindowsCredentialManagerAiStore(string targetPrefix = "CWCopilot/AI/")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPrefix);
        _store = new WindowsCredentialManagerStore(targetPrefix);
    }

    public void Save(string credentialId, string secret) => _store.Save(credentialId, secret);

    public string? Read(string credentialId) => _store.Read(credentialId);

    public bool Exists(string credentialId) => _store.Exists(credentialId);

    public void Delete(string credentialId) => _store.Delete(credentialId);

    public static string BuildCredentialId(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        string normalized = providerId.Trim().ToLowerInvariant();
        if (!normalized.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new ArgumentException("Invalid AI provider id.", nameof(providerId));
        }

        return $"provider.{normalized}";
    }
}
