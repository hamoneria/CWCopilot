namespace CWCopilot.Storage.Credentials;

public interface ISecretStore
{
    void Save(string credentialId, string secret);

    string? Read(string credentialId);

    bool Exists(string credentialId);

    void Delete(string credentialId);
}
