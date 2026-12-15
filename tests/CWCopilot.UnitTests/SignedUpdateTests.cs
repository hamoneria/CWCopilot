using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CWCopilot.Storage.Updates;

namespace CWCopilot.UnitTests;

public sealed class SignedUpdateTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cwcopilot-update-synthetic-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public SignedUpdateTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void SignedDeltaSurvivesInsertedBytesAndPreservesProfilesOnInstallAndRollback()
    {
        byte[] baseline = new byte[2 * 1024 * 1024]; new Random(17).NextBytes(baseline);
        byte[] next = [.. baseline.AsSpan(0, 900000), .. Encoding.UTF8.GetBytes("synthetic-new-release"), .. baseline.AsSpan(900000)];
        string executable = Write("CWCopilot.exe", baseline);
        string newExecutable = Write("next.exe", next);
        string profile = Write("operator.json", "{\"callsign\":\"XX0TEST\"}"u8.ToArray());
        string log = Write("contacts.adi", "<CALL:7>XX1TEST<EOR>"u8.ToArray());
        string package = Path.Combine(_root, "delta.cwupdate");
        UpdateManifest manifest = SignedUpdatePackage.Create(executable, newExecutable, package, "1.0.0", "1.0.0", _signer.ExportPkcs8PrivateKey());

        Assert.True(new FileInfo(package).Length < next.Length / 8);
        Assert.True(manifest.Chunks.Count(chunk => chunk.BaseOffset is not null) > 10);
        UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo());
        Assert.Equal(next, File.ReadAllBytes(executable));
        Assert.NotNull(UpdateInstaller.FindPrevious(executable, _signer.ExportSubjectPublicKeyInfo()));
        UpdateInstaller.RollBack(executable, _signer.ExportSubjectPublicKeyInfo());

        Assert.Equal(baseline, File.ReadAllBytes(executable));
        Assert.Null(UpdateInstaller.FindPrevious(executable, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("{\"callsign\":\"XX0TEST\"}", File.ReadAllText(profile));
        Assert.Equal("<CALL:7>XX1TEST<EOR>", File.ReadAllText(log));
    }

    [Fact]
    public void WrongSignerAndDamagedPayloadAreRejectedBeforeTheExecutableChanges()
    {
        var (executable, package) = Prepare();
        using ECDsa unknown = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Install(executable, package, unknown.ExportSubjectPublicKeyInfo()));
        using (ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            archive.GetEntry("payload.bin")!.Delete();
            using Stream payload = archive.CreateEntry("payload.bin").Open(); payload.Write("corrupt"u8);
        }
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("synthetic-old", File.ReadAllText(executable));
    }

    [Fact]
    public void EqualVersionNumberDoesNotAllowAnotherBaseOrModifiedBackup()
    {
        var (executable, package) = Prepare();
        File.WriteAllText(executable, "different-build-same-version");
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo()));
        File.WriteAllText(executable, "synthetic-old");
        string transaction = UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo());
        File.WriteAllText(Path.Combine(transaction, "previous.exe"), "modified-backup");
        Assert.Null(UpdateInstaller.FindPrevious(executable, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Throws<InvalidOperationException>(() => UpdateInstaller.RollBack(executable, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("synthetic-new", File.ReadAllText(executable));
    }

    [Fact]
    public void LockedExecutableIsNotOverwrittenAndCanBeUpdatedAfterRelease()
    {
        var (executable, package) = Prepare();
        using (FileStream held = new(executable, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("synthetic-old", File.ReadAllText(executable));
        UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo());
        Assert.Equal("synthetic-new", File.ReadAllText(executable));
    }

    [Fact]
    public void IdenticalBytesDoNotProduceAMisleadingUpdateRegardlessOfVersionLabel()
    {
        string executable = Write("CWCopilot.exe", "synthetic-identical-release"u8.ToArray());
        string package = Path.Combine(_root, "unchanged.cwupdate");
        Assert.Throws<InvalidOperationException>(() => SignedUpdatePackage.Create(executable, executable, package,
            "1.0.0", "1.0.1", _signer.ExportPkcs8PrivateKey()));
        Assert.False(File.Exists(package));
    }

    [Fact]
    public void ManifestTamperingAndAdditionalArchiveEntriesCannotInstall()
    {
        var (executable, package) = Prepare();
        using (ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            using Stream extra = archive.CreateEntry("../unexpected.exe").Open();
            extra.Write("synthetic-untrusted"u8);
        }
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("synthetic-old", File.ReadAllText(executable));
        Assert.False(File.Exists(Path.Combine(_root, "unexpected.exe")));
        using (ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            archive.GetEntry("../unexpected.exe")!.Delete();
            archive.GetEntry("manifest.json")!.Delete();
            using Stream manifest = archive.CreateEntry("manifest.json").Open();
            manifest.Write("{\"format\":1,\"version\":\"9.9.9\"}"u8);
        }
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("synthetic-old", File.ReadAllText(executable));
    }

    [Fact]
    public void EvenSignedOutOfRangeBaseReferenceLeavesInstalledProgramIntact()
    {
        var (executable, package) = Prepare();
        VerifiedUpdate original = SignedUpdatePackage.Verify(package, _signer.ExportSubjectPublicKeyInfo());
        UpdateManifest malformed = original.Manifest with
        {
            Chunks = [new(long.MaxValue, (int)original.Manifest.Length)],
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()))
        };
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(malformed, Json);
        using (ZipArchive archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            foreach (ZipArchiveEntry entry in archive.Entries.ToArray()) entry.Delete();
            using (Stream content = archive.CreateEntry("manifest.json").Open()) content.Write(manifest);
            using (Stream signature = archive.CreateEntry("signature.bin").Open())
                signature.Write(_signer.SignData(manifest, HashAlgorithmName.SHA256));
            archive.CreateEntry("payload.bin");
        }
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Install(executable, package, _signer.ExportSubjectPublicKeyInfo()));
        Assert.Equal("synthetic-old", File.ReadAllText(executable));
    }

    private (string Executable, string Package) Prepare()
    {
        string executable = Write("CWCopilot.exe", "synthetic-old"u8.ToArray());
        string next = Write("next.exe", "synthetic-new"u8.ToArray());
        string package = Path.Combine(_root, "delta.cwupdate");
        SignedUpdatePackage.Create(executable, next, package, "1.0.0", "1.0.0", _signer.ExportPkcs8PrivateKey());
        return (executable, package);
    }
    private string Write(string name, byte[] bytes) { string path = Path.Combine(_root, name); File.WriteAllBytes(path, bytes); return path; }
    public void Dispose() { _signer.Dispose(); Directory.Delete(_root, true); }
}
