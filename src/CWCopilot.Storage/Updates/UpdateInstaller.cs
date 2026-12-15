namespace CWCopilot.Storage.Updates;

public sealed record PreviousRelease(string Directory, string Version, string Sha256);

public static class UpdateInstaller
{
    public static PreviousRelease? FindPrevious(string executable, ReadOnlySpan<byte> publicKey)
    {
        string directory = TransactionRoot(executable);
        if (!System.IO.Directory.Exists(directory)) return null;
        string current = SignedUpdatePackage.HashFile(executable);
        foreach (string transaction in System.IO.Directory.EnumerateDirectories(directory).OrderDescending(StringComparer.Ordinal))
        {
            try
            {
                UpdateManifest proof = ReadProof(transaction, publicKey);
                string backup = Path.Combine(transaction, "previous.exe");
                if (current.Equals(proof.Sha256, StringComparison.OrdinalIgnoreCase) && File.Exists(backup) &&
                    SignedUpdatePackage.HashFile(backup).Equals(proof.BaseSha256, StringComparison.OrdinalIgnoreCase))
                    return new(transaction, proof.BaseVersion, proof.BaseSha256);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException) { }
        }
        return null;
    }

    public static string Install(string executable, string package, ReadOnlySpan<byte> publicKey)
    {
        EnsureInstallationPath(executable);
        using FileStream updateLock = Lock(executable);
        string transaction = Path.Combine(TransactionRoot(executable), DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(transaction);
        string staged = Path.Combine(transaction, "ready.exe");
        VerifiedUpdate update = SignedUpdatePackage.Reconstruct(package, executable, staged, publicKey);
        File.WriteAllBytes(Path.Combine(transaction, "manifest.json"), update.ManifestBytes);
        File.WriteAllBytes(Path.Combine(transaction, "signature.bin"), update.Signature);
        // File.Replace атомарно сохраняет старый EXE; открытый EXE даёт отказ, а не частичную запись.
        File.Replace(staged, executable, Path.Combine(transaction, "previous.exe"));
        return transaction;
    }

    public static void RollBack(string executable, ReadOnlySpan<byte> publicKey)
    {
        EnsureInstallationPath(executable);
        using FileStream updateLock = Lock(executable);
        PreviousRelease previous = FindPrevious(executable, publicKey) ?? throw new InvalidOperationException("Проверенной предыдущей сборки для возврата нет.");
        string staged = Path.Combine(previous.Directory, "rollback-" + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(Path.Combine(previous.Directory, "previous.exe"), staged);
        if (!SignedUpdatePackage.HashFile(staged).Equals(previous.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Предыдущая сборка повреждена.");
        File.Replace(staged, executable, Path.Combine(previous.Directory, "replaced.exe"));
    }

    public static string TransactionRoot(string executable) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, ".cwupdates", "history");

    private static FileStream Lock(string executable)
    {
        string directory = Path.GetDirectoryName(TransactionRoot(executable))!;
        System.IO.Directory.CreateDirectory(directory);
        return new FileStream(Path.Combine(directory, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static UpdateManifest ReadProof(string transaction, ReadOnlySpan<byte> publicKey)
    {
        string manifestPath = Path.Combine(transaction, "manifest.json");
        string signaturePath = Path.Combine(transaction, "signature.bin");
        if (new FileInfo(manifestPath).Length > 8 * 1024 * 1024 || new FileInfo(signaturePath).Length > 256)
            throw new InvalidDataException("Слишком большой манифест предыдущей сборки.");
        return SignedUpdatePackage.VerifyProof(File.ReadAllBytes(manifestPath), File.ReadAllBytes(signaturePath), publicKey);
    }

    public static void EnsureInstallationPath(string executable)
    {
        if (!Path.GetFileName(executable).Equals("CWCopilot.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Обновление поддерживается только для единого CWCopilot.exe.");
        string? directory = Path.GetDirectoryName(Path.GetFullPath(executable));
        while (directory is not null)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Установка через ссылку или junction не поддерживается.");
            directory = Path.GetDirectoryName(directory);
        }
        if ((File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("EXE не должен быть ссылкой.");
        string updates = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, ".cwupdates");
        if (System.IO.Directory.Exists(updates) && (File.GetAttributes(updates) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Каталог обновлений не должен быть ссылкой.");
        string history = Path.Combine(updates, "history");
        if (System.IO.Directory.Exists(history))
        {
            if ((File.GetAttributes(history) & FileAttributes.ReparsePoint) != 0 || System.IO.Directory.EnumerateDirectories(history)
                .Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("История обновлений не должна содержать ссылок.");
        }
    }
}
