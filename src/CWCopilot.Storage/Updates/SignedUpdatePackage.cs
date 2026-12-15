using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CWCopilot.Storage.Updates;

public sealed record UpdateChunk(long? BaseOffset, int Length);
public sealed record UpdateManifest(int Format, string BaseVersion, string Version, string BaseSha256,
    string Sha256, long Length, string PayloadSha256, UpdateChunk[] Chunks);
public sealed record VerifiedUpdate(UpdateManifest Manifest, byte[] ManifestBytes, byte[] Signature, long PackageLength);

public static partial class SignedUpdatePackage
{
    public const long MaximumExecutableLength = 512L * 1024 * 1024;
    private const int MaximumManifestLength = 8 * 1024 * 1024;
    private static readonly string[] EntryNames = ["manifest.json", "signature.bin", "payload.bin"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static VerifiedUpdate Verify(string packagePath, ReadOnlySpan<byte> trustedPublicKey)
    {
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        if (archive.Entries.Count != 3 || EntryNames.Any(name => archive.Entries.Count(e => e.FullName == name) != 1))
            throw new InvalidDataException("Неподдерживаемый состав пакета обновления.");
        byte[] manifestBytes = ReadSmallEntry(archive.GetEntry("manifest.json")!, MaximumManifestLength);
        byte[] signature = ReadSmallEntry(archive.GetEntry("signature.bin")!, 256);
        using ECDsa signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(trustedPublicKey, out int consumed);
        if (consumed != trustedPublicKey.Length || !signer.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("Подпись обновления не подтверждена. Этот пакет устанавливать нельзя.");
        UpdateManifest manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, Json)
            ?? throw new InvalidDataException("Пустой манифест обновления.");
        ValidateManifest(manifest);
        ZipArchiveEntry payload = archive.GetEntry("payload.bin")!;
        long literalLength = manifest.Chunks.Where(chunk => chunk.BaseOffset is null).Sum(chunk => (long)chunk.Length);
        if (payload.Length != literalLength) throw new InvalidDataException("Неверная длина данных обновления.");
        using Stream content = payload.Open();
        string actual = Convert.ToHexString(SHA256.HashData(content));
        if (!actual.Equals(manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Данные пакета повреждены.");
        return new(manifest, manifestBytes, signature, new FileInfo(packagePath).Length);
    }

    public static UpdateManifest Create(string baseExecutable, string newExecutable, string outputPath,
        string baseVersion, string version, ReadOnlySpan<byte> privateKey)
    {
        ValidateVersion(baseVersion); ValidateVersion(version);
        ValidateLength(new FileInfo(baseExecutable).Length); ValidateLength(new FileInfo(newExecutable).Length);
        byte[] baseline = File.ReadAllBytes(baseExecutable);
        byte[] next = File.ReadAllBytes(newExecutable);
        if (baseline.AsSpan().SequenceEqual(next)) throw new InvalidOperationException("Эта сборка не изменилась: пакет обновления не требуется.");
        Dictionary<string, (int Offset, int Length)> index = new(StringComparer.Ordinal);
        foreach ((int offset, int length) in Split(baseline))
            index.TryAdd(Convert.ToHexString(SHA256.HashData(baseline.AsSpan(offset, length))), (offset, length));
        List<UpdateChunk> chunks = [];
        using MemoryStream payload = new();
        foreach ((int offset, int length) in Split(next))
        {
            string key = Convert.ToHexString(SHA256.HashData(next.AsSpan(offset, length)));
            if (index.TryGetValue(key, out var prior) && prior.Length == length)
                chunks.Add(new(prior.Offset, length));
            else { chunks.Add(new(null, length)); payload.Write(next, offset, length); }
        }
        UpdateManifest manifest = new(1, baseVersion, version,
            Convert.ToHexString(SHA256.HashData(baseline)), Convert.ToHexString(SHA256.HashData(next)), next.LongLength,
            Convert.ToHexString(SHA256.HashData(payload.GetBuffer().AsSpan(0, (int)payload.Length))), chunks.ToArray());
        ValidateManifest(manifest);
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        using ECDsa signer = ECDsa.Create();
        signer.ImportPkcs8PrivateKey(privateKey, out int consumed);
        if (consumed != privateKey.Length || signer.KeySize != 256) throw new InvalidDataException("Нужен ключ подписи ECDSA P-256.");
        byte[] signature = signer.SignData(manifestBytes, HashAlgorithmName.SHA256);
        using FileStream file = new(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using ZipArchive archive = new(file, ZipArchiveMode.Create);
        WriteEntry(archive, "manifest.json", manifestBytes);
        WriteEntry(archive, "signature.bin", signature);
        WriteEntry(archive, "payload.bin", payload.GetBuffer().AsSpan(0, (int)payload.Length));
        return manifest;
    }

    public static VerifiedUpdate Reconstruct(string packagePath, string baseExecutable, string destination,
        ReadOnlySpan<byte> trustedPublicKey)
    {
        VerifiedUpdate update = Verify(packagePath, trustedPublicKey);
        if (!HashFile(baseExecutable).Equals(update.Manifest.BaseSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Пакет создан для другой сборки. Нужен пакет для текущего идентификатора, даже если номер версии совпадает.");
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        using Stream literals = archive.GetEntry("payload.bin")!.Open();
        using FileStream source = File.OpenRead(baseExecutable);
        using FileStream target = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[65536];
        foreach (UpdateChunk chunk in update.Manifest.Chunks)
        {
            Stream input = literals;
            if (chunk.BaseOffset is long offset)
            {
                if (offset > source.Length - chunk.Length) throw new InvalidDataException("Пакет ссылается за пределы исходной сборки.");
                source.Position = offset;
                input = source;
            }
            input.ReadExactly(buffer.AsSpan(0, chunk.Length));
            target.Write(buffer, 0, chunk.Length);
        }
        target.Flush(flushToDisk: true);
        target.Close();
        if (!HashFile(destination).Equals(update.Manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Восстановленная программа не прошла проверку SHA256.");
        return update;
    }

    internal static UpdateManifest VerifyProof(byte[] manifest, byte[] signature, ReadOnlySpan<byte> trustedPublicKey)
    {
        using ECDsa signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(trustedPublicKey, out _);
        if (!signer.VerifyData(manifest, signature, HashAlgorithmName.SHA256)) throw new InvalidDataException("Подпись предыдущего выпуска не подтверждена.");
        UpdateManifest result = JsonSerializer.Deserialize<UpdateManifest>(manifest, Json) ?? throw new InvalidDataException("Пустой манифест.");
        ValidateManifest(result);
        return result;
    }

    private static IEnumerable<(int Offset, int Length)> Split(byte[] bytes)
    {
        int start = 0;
        ulong hash = 0;
        for (int index = 0; index < bytes.Length; index++)
        {
            // Границы зависят от содержимого: вставка байтов не сдвигает все последующие блоки.
            hash = unchecked((hash << 1) + Gear(bytes[index]));
            int length = index - start + 1;
            if (length < 8192 || length < 65536 && (hash & 16383) != 0) continue;
            yield return (start, length);
            start = index + 1; hash = 0;
        }
        if (start < bytes.Length) yield return (start, bytes.Length - start);
    }

    private static ulong Gear(byte value)
    {
        ulong mixed = value + 0x9E3779B97F4A7C15UL;
        mixed = unchecked((mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9UL);
        mixed = unchecked((mixed ^ (mixed >> 27)) * 0x94D049BB133111EBUL);
        return mixed ^ (mixed >> 31);
    }

    private static void ValidateManifest(UpdateManifest manifest)
    {
        if (manifest.Format != 1 || manifest.Chunks is null || manifest.Chunks.Length is 0 or > 65536)
            throw new InvalidDataException("Неподдерживаемый формат обновления.");
        ValidateLength(manifest.Length); ValidateVersion(manifest.Version); ValidateVersion(manifest.BaseVersion);
        foreach (string hash in new[] { manifest.BaseSha256, manifest.Sha256, manifest.PayloadSha256 })
            if (hash is null || !HashPattern().IsMatch(hash)) throw new InvalidDataException("Неверный SHA256 манифеста.");
        if (manifest.Chunks.Any(chunk => chunk is null || chunk.Length is <= 0 or > 65536 || chunk.BaseOffset is < 0) ||
            manifest.Chunks.Sum(chunk => (long)chunk.Length) != manifest.Length)
            throw new InvalidDataException("Неверные блоки обновления.");
    }
    private static void ValidateVersion(string version)
    {
        if (version is null || version.Length > 80 || !VersionPattern().IsMatch(version)) throw new InvalidDataException("Неверная версия обновления.");
    }
    private static void ValidateLength(long length)
    {
        if (length is <= 0 or > MaximumExecutableLength) throw new InvalidDataException("Недопустимый размер программы.");
    }
    private static byte[] ReadSmallEntry(ZipArchiveEntry entry, int maximum)
    {
        if (entry.Length <= 0 || entry.Length > maximum) throw new InvalidDataException("Неверная длина манифеста или подписи.");
        using Stream source = entry.Open();
        byte[] result = new byte[(int)entry.Length]; source.ReadExactly(result); return result;
    }
    private static void WriteEntry(ZipArchive archive, string name, ReadOnlySpan<byte> data)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using Stream output = entry.Open(); output.Write(data);
    }
    [GeneratedRegex("\\A[0-9A-Fa-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex HashPattern();
    [GeneratedRegex("\\A[0-9]+\\.[0-9]+\\.[0-9]+(?:[.+-][A-Za-z0-9.+-]+)?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
