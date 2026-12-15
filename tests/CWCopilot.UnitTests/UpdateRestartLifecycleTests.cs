using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using CWCopilot.Desktop.Updates;
using CWCopilot.Storage.Settings;
using CWCopilot.Storage.Updates;

namespace CWCopilot.UnitTests;

public sealed class UpdateRestartLifecycleTests : IDisposable
{
    private const string SelectedProfileId = "11111111111111111111111111111111";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cwcopilot-restart-synthetic-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public UpdateRestartLifecycleTests() => Directory.CreateDirectory(_root);

    [Theory]
    [InlineData(LaunchRole.Local)]
    [InlineData(LaunchRole.Server)]
    [InlineData(LaunchRole.Client)]
    public async Task PreparedHelperRestartsOnlyAfterInstallAndKeepsTheExactSelectedProfile(LaunchRole role)
    {
        string data = Path.Combine(_root, "synthetic-data");
        LaunchProfileStore profiles = new(Path.Combine(data, "settings"));
        LaunchProfile profile = new()
        {
            Id = SelectedProfileId,
            Name = "Synthetic selected station",
            Role = role,
            Training = role != LaunchRole.Client,
            HostsTrainingRoom = role != LaunchRole.Client,
            AccessMode = LaunchAccessMode.TrustedNetwork
        };
        profiles.Save(new(1, 0, profile.Id, [profile]));
        string catalogPath = Path.Combine(profiles.DirectoryPath, "launch-profiles.json");
        byte[] catalog = await File.ReadAllBytesAsync(catalogPath);
        string executable = Path.Combine(_root, "CWCopilot.exe");
        string next = Path.Combine(_root, "next.exe");
        string package = Path.Combine(_root, "release.cwupdate");
        await File.WriteAllTextAsync(executable, "synthetic-old-program");
        await File.WriteAllTextAsync(next, "synthetic-new-program");
        SignedUpdatePackage.Create(executable, next, package, "1.0.0", "1.0.1", _signer.ExportPkcs8PrivateKey());

        UpdateTicket requested = new(executable, package, false, int.MaxValue, data, profile.Id, InterfaceLanguage: "ru");
        ProcessStartInfo helper = UpdateBootstrap.Prepare(requested, _signer.ExportSubjectPublicKeyInfo());
        Assert.False(helper.UseShellExecute);
        Assert.True(helper.CreateNoWindow);
        Assert.Equal("--apply-update", helper.ArgumentList[0]);
        Assert.Equal(2, helper.ArgumentList.Count);
        Assert.Equal("synthetic-old-program", await File.ReadAllTextAsync(helper.FileName));
        UpdateTicket ticket = JsonSerializer.Deserialize<UpdateTicket>(await File.ReadAllTextAsync(helper.ArgumentList[1]), Json)!;
        Assert.True(ticket.Restart);
        Assert.Equal(requested.ProfileId, ticket.ProfileId);
        Assert.Equal(requested.DataRoot, ticket.DataRoot);
        Assert.Equal(requested.ParentProcessId, ticket.ParentProcessId);
        Assert.Equal("ru", ticket.InterfaceLanguage);
        Assert.NotEqual(package, ticket.Package);
        Assert.Equal(SignedUpdatePackage.HashFile(package), SignedUpdatePackage.HashFile(ticket.Package!));

        ProcessStartInfo? launched = null;
        int launchCount = 0;
        Assert.Equal(0, await UpdateBootstrap.ApplyAsync(helper.ArgumentList[1], _signer.ExportSubjectPublicKeyInfo(), start =>
        {
            launchCount++;
            Assert.Equal("synthetic-new-program", File.ReadAllText(executable));
            Assert.NotNull(UpdateInstaller.FindPrevious(executable, _signer.ExportSubjectPublicKeyInfo()));
            launched = start;
            return null;
        }));
        Assert.Equal(1, launchCount);
        Assert.NotNull(launched);
        Assert.Equal(executable, launched.FileName);
        Assert.False(launched.UseShellExecute);
        Assert.True(launched.CreateNoWindow);
        Assert.Equal(new[] { "--launch-profile", profile.Id, "--data-root", data }, launched.ArgumentList);
        Assert.Equal(catalog, await File.ReadAllBytesAsync(catalogPath));
        Assert.Equal(profile, Assert.Single(profiles.Load().Profiles));
    }

    [Fact]
    public async Task OwnerThatHasNotExitedPreventsInstallAndDuplicateRestart()
    {
        string executable = Path.Combine(_root, "CWCopilot.exe");
        string next = Path.Combine(_root, "next.exe");
        string package = Path.Combine(_root, "release.cwupdate");
        await File.WriteAllTextAsync(executable, "synthetic-old-program");
        await File.WriteAllTextAsync(next, "synthetic-new-program");
        SignedUpdatePackage.Create(executable, next, package, "1.0.0", "1.0.1", _signer.ExportPkcs8PrivateKey());
        ProcessStartInfo helper = UpdateBootstrap.Prepare(new(executable, package, false,
            Environment.ProcessId, Path.Combine(_root, "synthetic-data"), SelectedProfileId, WaitSeconds: 1),
            _signer.ExportSubjectPublicKeyInfo());
        bool restarted = false;
        Assert.Equal(1, await UpdateBootstrap.ApplyAsync(helper.ArgumentList[1], _signer.ExportSubjectPublicKeyInfo(), _ =>
        { restarted = true; return null; }));
        Assert.False(restarted);
        Assert.Equal("synthetic-old-program", await File.ReadAllTextAsync(executable));
    }

    public void Dispose() { _signer.Dispose(); Directory.Delete(_root, true); }
}
