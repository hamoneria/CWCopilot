using System.Security.Cryptography;
using System.Text;

namespace CWCopilot.Agent;

public static class AgentAccessTokenValidator
{
    public static bool IsAuthorized(string expectedToken, string? suppliedToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedToken);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        byte[] suppliedBytes = Encoding.UTF8.GetBytes(suppliedToken ?? string.Empty);
        try
        {
            return suppliedBytes.Length == expectedBytes.Length &&
                CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(expectedBytes);
            CryptographicOperations.ZeroMemory(suppliedBytes);
        }
    }
}
