using System.Security.Cryptography;
using System.Text;

namespace CWCopilot.Storage.Settings;

public static class LaunchAccessSecret
{
    public static string? Encode(LaunchAccessMode mode, string? secret)
    {
        if (mode == LaunchAccessMode.TrustedNetwork || string.IsNullOrEmpty(secret)) return null;
        return mode == LaunchAccessMode.Password
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("CWCopilot/password/v1/" + secret)))
            : secret;
    }
}
