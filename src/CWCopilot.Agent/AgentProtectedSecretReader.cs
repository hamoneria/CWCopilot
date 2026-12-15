using System.Security.Cryptography;
using System.Text;

namespace CWCopilot.Agent;

internal static class AgentProtectedSecretReader
{
    public static string Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string protectedValue = File.ReadAllText(path).Trim();
        byte[] protectedBytes = Convert.FromHexString(protectedValue);
        byte[] plainBytes = ProtectedData.Unprotect(
            protectedBytes,
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.Unicode.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }
}
