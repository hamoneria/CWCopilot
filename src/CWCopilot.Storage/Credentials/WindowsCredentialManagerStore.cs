using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace CWCopilot.Storage.Credentials;

[SupportedOSPlatform("windows")]
public sealed class WindowsCredentialManagerStore(string targetPrefix) : ISecretStore
{
    private const int CredentialTypeGeneric = 1;
    private const int CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private readonly string _targetPrefix = ValidatePrefix(targetPrefix);

    public void Save(string credentialId, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        string target = BuildTarget(credentialId);
        byte[] secretBytes = Encoding.Unicode.GetBytes(secret);
        int byteLength = secretBytes.Length;
        IntPtr blob = Marshal.AllocHGlobal(secretBytes.Length);
        try
        {
            Marshal.Copy(secretBytes, 0, blob, secretBytes.Length);
            NativeCredential credential = new()
            {
                Type = CredentialTypeGeneric,
                TargetName = target,
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = blob,
                Persist = CredentialPersistLocalMachine,
                UserName = "CWCopilot"
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            if (blob != IntPtr.Zero)
            {
                byte[] zeros = new byte[byteLength];
                Marshal.Copy(zeros, 0, blob, zeros.Length);
                Marshal.FreeHGlobal(blob);
            }
        }
    }

    public string? Read(string credentialId)
    {
        if (!CredRead(BuildTarget(credentialId), CredentialTypeGeneric, 0, out IntPtr pointer))
        {
            int error = Marshal.GetLastWin32Error();
            return error == ErrorNotFound ? null : throw new Win32Exception(error);
        }

        try
        {
            NativeCredential credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return string.Empty;
            }

            byte[] bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.Unicode.GetString(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public bool Exists(string credentialId)
    {
        if (!CredRead(BuildTarget(credentialId), CredentialTypeGeneric, 0, out IntPtr pointer))
        {
            int error = Marshal.GetLastWin32Error();
            return error == ErrorNotFound ? false : throw new Win32Exception(error);
        }

        CredFree(pointer);
        return true;
    }

    public void Delete(string credentialId)
    {
        if (CredDelete(BuildTarget(credentialId), CredentialTypeGeneric, 0))
        {
            return;
        }

        int error = Marshal.GetLastWin32Error();
        if (error != ErrorNotFound)
        {
            throw new Win32Exception(error);
        }
    }

    private string BuildTarget(string credentialId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        if (!credentialId.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'))
        {
            throw new ArgumentException("Invalid credential id.", nameof(credentialId));
        }

        return _targetPrefix + credentialId;
    }

    private static string ValidatePrefix(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        if (!normalized.StartsWith("CWCopilot/", StringComparison.Ordinal) ||
            !normalized.EndsWith('/') ||
            !normalized.All(static character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '/'))
        {
            throw new ArgumentException("Invalid CWCopilot credential prefix.", nameof(value));
        }

        return normalized;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(
        string target,
        uint type,
        uint reservedFlag,
        out IntPtr credentialPointer);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
