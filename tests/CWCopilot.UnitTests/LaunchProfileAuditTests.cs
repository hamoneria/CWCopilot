using System.Net;
using System.Net.Sockets;
using CWCopilot.Agent;
using CWCopilot.Desktop;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class LaunchProfileAuditTests
{
    [Theory]
    [InlineData("")]
    [InlineData("{\"Id\":")]
    [InlineData("{\"Id\":\"invalid\"}")]
    public async Task BrokenRuntimeCacheCanBeReplacedWithoutChangingLaunchProfile(string broken)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-server-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "server-profile.json");
        try
        {
            Assert.Null(await ProductLaunchContext.ReadServerSnapshotAsync(path));
            await File.WriteAllTextAsync(path, broken);
            Assert.Null(await ProductLaunchContext.ReadServerSnapshotAsync(path));
            Assert.Equal(broken, await File.ReadAllTextAsync(path));
            LaunchProfile profile = new() { Name = "Synthetic cached station", Role = LaunchRole.Server };
            await ProductLaunchContext.WriteServerSnapshotAsync(path, profile);
            Assert.Equal(profile, await ProductLaunchContext.ReadServerSnapshotAsync(path));
            LaunchProfile updated = profile with { Name = "Synthetic updated station" };
            await ProductLaunchContext.WriteServerSnapshotAsync(path, updated);
            Assert.Equal(updated, await ProductLaunchContext.ReadServerSnapshotAsync(path));
            Assert.Empty(Directory.GetFiles(root, "*.tmp-*"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("health", true)]
    [InlineData("status", true)]
    [InlineData("watch", true)]
    [InlineData("robot", false)]
    [InlineData("radio", false)]
    [InlineData("audio", false)]
    [InlineData("stop", false)]
    public void ObservationProfileBlocksHeadlessMutationBeforeConnection(string operation, bool allowed)
    {
        LaunchProfile profile = new() { Role = LaunchRole.Client, MonitorOnly = true };
        if (allowed) ProductEntryPoint.ValidateHeadlessAccess(profile, ["agent", operation]);
        else Assert.Throws<InvalidOperationException>(() => ProductEntryPoint.ValidateHeadlessAccess(profile, ["agent", operation]));
        ProductEntryPoint.ValidateHeadlessAccess(profile with { MonitorOnly = false }, ["agent", operation]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LocalProfileAllowsOnlyOneOwnerButAnotherProfileCanOpen(bool firstHeadless, bool secondHeadless)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-single-window-" + Guid.NewGuid().ToString("N"));
        const string profileId = "synthetic-local-profile";
        try
        {
            using (LocalProfileInstance first = new(root, profileId, firstHeadless))
            {
                Assert.True(first.IsOwner);
                Exception? failure = null;
                Thread duplicate = new(() =>
                {
                    try
                    {
                        using LocalProfileInstance second = new(root, profileId, secondHeadless);
                        Assert.False(second.IsOwner);
                        Assert.Equal(!firstHeadless, second.OwnerHasWindow);
                        using LocalProfileInstance other = new(root, "synthetic-other-profile");
                        Assert.True(other.IsOwner);
                    }
                    catch (Exception exception) { failure = exception; }
                });
                duplicate.Start();
                Assert.True(duplicate.Join(TimeSpan.FromSeconds(5)));
                Assert.Null(failure);
            }
            using LocalProfileInstance reopened = new(root, profileId);
            Assert.True(reopened.IsOwner);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task HeadlessOwnershipCanBeReleasedOnAnotherThread()
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-async-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            LocalProfileInstance first = new(root, "synthetic-async", headless: true);
            Assert.True(first.IsOwner);
            await Task.Run(first.Dispose);
            using LocalProfileInstance second = new(root, "synthetic-async", headless: true);
            Assert.True(second.IsOwner);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConcurrentLaunchWaitsForFirstServerBootstrapAndReleasesLock()
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-bootstrap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        FileStream? first = null;
        FileStream? second = null;
        try
        {
            first = await ProductLaunchContext.AcquireServerStartupLockAsync(root);
            Task<FileStream> pending = ProductLaunchContext.AcquireServerStartupLockAsync(root);
            await Task.Delay(150);
            Assert.False(pending.IsCompleted);
            await first.DisposeAsync();
            first = null;
            second = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            await second.DisposeAsync();
            second = null;
            using FileStream third = await ProductLaunchContext.AcquireServerStartupLockAsync(root);
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("{", "read")]
    [InlineData("{\"version\":1,\"revision\":0,\"profiles\":[null]}", "null")]
    [InlineData("{\"version\":1,\"revision\":-1,\"profiles\":[]}", "revision")]
    public void CorruptCatalogReportsValidationErrorAndPreservesOriginal(string content, string scenario)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-catalog-" + scenario + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "launch-profiles.json");
        try
        {
            File.WriteAllText(path, content);
            Assert.Throws<InvalidDataException>(() => new LaunchProfileStore(root).Load());
            Assert.Equal(content, File.ReadAllText(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StationHandshakePreservesExplicitObservationMode(bool observe)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-observe-profile-" + Guid.NewGuid().ToString("N"));
        using TcpListener reservation = new(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        Uri address = new($"http://127.0.0.1:{port}");
        const string token = "synthetic-observe-profile-token-000000000000";
        var server = await AgentHostApplication.CreateAsync([], new(root, root, true),
            new AgentOptions(address) { RemoteAccessEnabled = true, AccessToken = token },
            new("synthetic-observe", address, token, true));
        try
        {
            await server.StartAsync();
            DesktopStartupConfiguration configuration = new(address, token, true, ReadOnlyObserver: observe);
            DesktopStartupConfiguration connected = await DesktopStartupCoordinator.ResolveActiveStationAsync(configuration);
            Assert.Equal(observe, connected.ReadOnlyObserver);
            Assert.True(connected.IsTraining);
            Assert.False(string.IsNullOrWhiteSpace(connected.ServerId));
        }
        finally
        {
            await server.StopAsync();
            await server.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
