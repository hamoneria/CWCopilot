using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Agent.Training;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CWCopilot.Desktop;

public static class ProductEntryPoint
{
    public static async Task<int> RunHeadlessAsync(string[] args, Func<IAgentApiClient, string[], Task<int>> command)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(command);
        int commandIndex = Array.IndexOf(args, "agent");
        if (commandIndex < 0) throw new ArgumentException("Use --headless --launch-profile <id> agent <command>.");
        ProductLaunchContext.Configure(args[..commandIndex]);
        LaunchProfile profile = ProductLaunchContext.Profile ?? throw new InvalidOperationException(UiText.Get("ProductProfileNotSelected"));
        ValidateHeadlessAccess(profile, args[commandIndex..]);
        using LocalProfileInstance? localInstance = profile.Role == LaunchRole.Local
            ? new(ProductLaunchContext.Root, profile.Id, headless: true) : null;
        if (localInstance is { IsOwner: false })
            throw new InvalidOperationException(UiText.Get("LocalProfileAlreadyOpen"));
        if (profile.Role != LaunchRole.Client) await ProductLaunchContext.EnsureServerAsync(profile).ConfigureAwait(false);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
        using HttpClient events = new() { Timeout = Timeout.InfiniteTimeSpan };
        string? token = profile.Role == LaunchRole.Client ? ProductLaunchContext.ReadClientToken(profile) : ProductLaunchContext.ReadLocalToken(profile);
        if (profile.MonitorOnly && profile.Role != LaunchRole.Client && token is not null) token = ProductLaunchContext.CreateMonitorToken(token);
        Uri address = new(profile.Role == LaunchRole.Client ? profile.ServerUrl : $"http://127.0.0.1:{profile.Port}");
        await using RustDeskHttpRelay? relay = profile.Role == LaunchRole.Client && profile.RustDeskCompatibilityRelay is true
            ? RustDeskHttpRelay.Start(address) : null;
        AgentApiClient client = new(http, relay?.LocalUri ?? address,
            token, "headless-" + profile.Id, events);
        try { return await command(client, args[commandIndex..]).ConfigureAwait(false); }
        finally { await ProductLaunchContext.StopOwnedServerAsync().ConfigureAwait(false); }
    }

    internal static void ValidateHeadlessAccess(LaunchProfile profile, IReadOnlyList<string> command)
    {
        if (profile.MonitorOnly && command.Count >= 2 &&
            !(command.Count == 3 && command[1].Equals("session", StringComparison.OrdinalIgnoreCase) &&
                command[2].Equals("status", StringComparison.OrdinalIgnoreCase)) &&
            !new[] { "health", "status", "watch" }.Contains(command[1], StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiText.Get("MonitorProfileCommandDenied"));
    }

    [STAThread]
    public static int Run(string[] args)
    {
        try
        {
            ProductLaunchContext.Configure(args);
            if (args.Contains("--server-host", StringComparer.Ordinal))
            {
                ProductLaunchContext.RunServerAsync().GetAwaiter().GetResult();
                return 0;
            }
            App application = new();
            application.InitializeComponent();
            return application.Run();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            if (args.Contains("--server-host", StringComparer.Ordinal))
            {
                Console.Error.WriteLine(CWCopilot.Runtime.Diagnostics.DiagnosticTextSanitizer.Sanitize(exception.Message));
                return 1;
            }
            MessageBox.Show(UiText.DescribeFailure(exception),
                UiText.Get("ProductStartupTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            try { ProductLaunchContext.StopOwnedServerAsync().GetAwaiter().GetResult(); }
            finally
            {
                ProductLaunchContext.LocalWindowInstance?.Dispose();
                ProductLaunchContext.LocalWindowInstance = null;
            }
        }
    }
}

internal static class ProductLaunchContext
{
    public static bool Enabled { get; private set; }
    public static string Root { get; private set; } = "";
    public static LaunchProfile? Profile { get; private set; }
    public static DesktopStartupConfiguration? Configuration { get; private set; }
    public static CWCopilotDataPaths? ClientPaths { get; private set; }
    public static LaunchProfileStore Store => new(Path.Combine(Root, "settings"));
    public static WindowsCredentialManagerStore Credentials => new("CWCopilot/Product/");
    public static bool ChooseProfile { get; private set; }
    public static bool OpenHardwareSettings { get; private set; }
    public static LocalProfileInstance? LocalWindowInstance { get; internal set; }
    private static bool _openClient;
    private static bool _background;
    private static int? _parentProcessId;
    private static string? _shutdownEventName;
    private static EventWaitHandle? _ownedShutdown;
    private static Process? _ownedServer;
    public static string RestartArguments => Profile is null ? "" : $"--launch-profile {Profile.Id} --data-root \"{Root}\"";

    public static void Configure(string[] args)
    {
        Enabled = true;
        ChooseProfile = false;
        OpenHardwareSettings = false;
        _openClient = false;
        _background = false;
        _parentProcessId = null;
        _shutdownEventName = null;
        Configuration = null;
        ClientPaths = null;
        Root = CWCopilotDataPaths.Resolve(AppContext.BaseDirectory).UserRoot;
        string? profileId = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data-root" && i + 1 < args.Length) Root = Path.GetFullPath(args[++i]);
            else if (args[i] == "--launch-profile" && i + 1 < args.Length) profileId = args[++i];
            else if (args[i] == "--configure") ChooseProfile = true;
            else if (args[i] == "--open-client") _openClient = true;
            else if (args[i] == "--configure-radio") { OpenHardwareSettings = true; _openClient = true; }
            else if (args[i] == "--background") _background = true;
            else if (args[i] == "--parent-process" && i + 1 < args.Length) _parentProcessId = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--shutdown-event" && i + 1 < args.Length) _shutdownEventName = args[++i];
            else if (args[i] != "--server-host") throw new ArgumentException(UiText.Get("ProductUnknownArgument"));
        }
        LaunchProfileCatalog catalog = Store.Load();
        Profile = catalog.Profiles.FirstOrDefault(p => p.Id == (profileId ?? catalog.SelectedId));
        if (profileId is not null && Profile is null) throw new InvalidOperationException(UiText.Get("ProductProfileMissing"));
    }

    public static CWCopilotDataPaths ServerPaths(LaunchProfile profile)
    {
        string stationRoot = Path.Combine(Root, profile.Training ? "training" : "stations", profile.Id);
        return new(stationRoot, stationRoot, true);
    }

    public static string? ReadToken(LaunchProfile profile) => LaunchAccessSecret.Encode(profile.AccessMode,
        string.IsNullOrEmpty(profile.RoomCredentialId) ? null : Credentials.Read(profile.RoomCredentialId));

    public static string? ReadLocalToken(LaunchProfile profile) => profile.LocalCredentialId is { } id
        ? Credentials.Read(id) : ReadToken(profile);

    public static string? ReadClientToken(LaunchProfile profile)
    {
        Uri address = LaunchProfileStore.ValidateOrigin(profile.ServerUrl);
        LaunchProfile? local = address.IsLoopback && profile.RustDeskCompatibilityRelay is not true ? Store.Load().Profiles.FirstOrDefault(p =>
            p.Role != LaunchRole.Client && p.Port == address.Port) : null;
        if (local is null) return ReadToken(profile);
        string? token = ReadLocalToken(local);
        return profile.MonitorOnly && token is not null ? CreateMonitorToken(token) : token;
    }

    public static string? ReadRoomToken(LaunchProfile profile)
    {
        Uri room = LaunchProfileStore.ValidateOrigin(profile.RoomUrl!);
        LaunchProfile? local = room.IsLoopback && profile.RustDeskCompatibilityRelay is not true ? Store.Load().Profiles.FirstOrDefault(p =>
            p.Training && p.HostsTrainingRoom && p.Role != LaunchRole.Client && p.Port == room.Port) : null;
        return local is null ? ReadToken(profile) : ReadLocalToken(local);
    }

    public static async Task<bool> PrepareAsync(Window owner)
    {
        if (Profile is null || ChooseProfile)
        {
            LaunchProfilesWindow picker = new(Store, Profile?.Id) { Owner = owner };
            if (picker.ShowDialog() != true) return false;
            Profile = picker.SelectedProfile;
        }
        LaunchProfile profile = Profile ?? throw new InvalidOperationException(UiText.Get("ProductProfileNotSelected"));
        if (profile.Role == LaunchRole.Local)
        {
            LocalProfileInstance instance = new(Root, profile.Id);
            if (!instance.IsOwner)
            {
                bool activated = instance.OwnerHasWindow;
                instance.Dispose();
                if (!activated) throw new InvalidOperationException(UiText.Get("LocalProfileAlreadyOpen"));
                return false;
            }
            LocalWindowInstance = instance;
        }
        ClientPaths = new(ServerPaths(profile).MachineRoot, Path.Combine(Root, "clients", profile.Id), true);
        Uri uri = profile.Role == LaunchRole.Client ? new(profile.ServerUrl) : new($"http://127.0.0.1:{profile.Port}");
        string? token = profile.Role == LaunchRole.Client ? ReadClientToken(profile) : ReadLocalToken(profile);
        if (profile.Role != LaunchRole.Client)
        {
            await EnsureServerAsync(profile).ConfigureAwait(true);
            if (profile.Role == LaunchRole.Server && !_openClient)
            {
                if (_background) return false;
                using ServerReadyWindow ready = new(profile) { Owner = owner };
                if (ready.ShowDialog() != true) return false;
                OpenHardwareSettings = ready.RequestedHardwareSettings;
            }
        }
        string? clientToken = profile.MonitorOnly && profile.Role != LaunchRole.Client && token is not null ? CreateMonitorToken(token) : token;
        Configuration = new(uri, clientToken, RemoteAgent: profile.Role == LaunchRole.Client,
            RustDeskCompatibilityRelay: profile.Role == LaunchRole.Client && profile.RustDeskCompatibilityRelay is true,
            StationProfileId: profile.Id, StationProfileName: profile.Name,
            ReadOnlyObserver: profile.MonitorOnly);
        return true;
    }

    public static Process StartProfile(LaunchProfile profile, bool server = false)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "CWCopilot.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException(UiText.Get("ProductExecutableMissing"));
        ProcessStartInfo start = new(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add("--launch-profile"); start.ArgumentList.Add(profile.Id);
        start.ArgumentList.Add("--data-root"); start.ArgumentList.Add(Root);
        if (server) start.ArgumentList.Add("--server-host");
        if (server && profile.Role == LaunchRole.Local)
        {
            string eventName = "Local\\CWCopilot-" + Guid.NewGuid().ToString("N");
            _ownedShutdown = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
            start.ArgumentList.Add("--parent-process"); start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--shutdown-event"); start.ArgumentList.Add(eventName);
        }
        return Process.Start(start) ?? throw new InvalidOperationException(UiText.Get("ProductProcessFailed"));
    }

    internal static async Task EnsureServerAsync(LaunchProfile profile)
    {
        string directory = ServerPaths(profile).MachineSettingsDirectory;
        Directory.CreateDirectory(directory);
        using FileStream startupLock = await AcquireServerStartupLockAsync(directory).ConfigureAwait(true);
        await EnsureServerCoreAsync(profile).ConfigureAwait(true);
    }

    internal static async Task<FileStream> AcquireServerStartupLockAsync(string directory)
    {
        string path = Path.Combine(directory, "server-start.lock");
        long started = Environment.TickCount64;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
            {
                if (Environment.TickCount64 - started >= 45_000)
                    throw new TimeoutException(UiText.Get("ProductServerTimeout"), exception);
                await Task.Delay(100).ConfigureAwait(true);
            }
        }
    }

    private static async Task EnsureServerCoreAsync(LaunchProfile profile)
    {
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(1) };
        AgentApiClient api = new(http, new Uri($"http://127.0.0.1:{profile.Port}"), ReadLocalToken(profile), "product-bootstrap");
        string snapshotPath = Path.Combine(ServerPaths(profile).MachineSettingsDirectory, "server-profile.json");
        LaunchProfile? runningProfile = await ReadServerSnapshotAsync(snapshotPath).ConfigureAwait(true);
        using HttpClient runningHttp = new() { Timeout = TimeSpan.FromSeconds(1) };
        AgentApiClient runningApi = runningProfile is { } previous && previous.Port != profile.Port
            ? new(runningHttp, new Uri($"http://127.0.0.1:{previous.Port}"), ReadLocalToken(previous), "product-bootstrap") : api;
        if (await ProbeAsync(runningApi, profile).ConfigureAwait(true))
        {
            if (runningProfile == profile) return;
            try
            {
                using EventWaitHandle stop = EventWaitHandle.OpenExisting(ServerStopEventName(profile));
                stop.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            { throw new InvalidOperationException(UiText.Get("ServerOldVersionRestart")); }
            for (int attempt = 0; attempt < 150; attempt++)
            {
                await Task.Delay(200).ConfigureAwait(true);
                if (!await ProbeAsync(runningApi, profile).ConfigureAwait(true) && CanOpenStationLock(profile)) break;
                if (attempt == 149) throw new TimeoutException(UiText.Get("ProductServerTimeout"));
            }
        }
        Process process = StartProfile(profile, server: true);
        if (profile.Role == LaunchRole.Local) _ownedServer = process;
        try
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if (process.HasExited) throw new InvalidOperationException(UiText.Get("ProductServerExited"));
                await Task.Delay(200).ConfigureAwait(true);
                if (await ProbeAsync(api, profile).ConfigureAwait(true)) return;
            }
            throw new TimeoutException(UiText.Get("ProductServerTimeout"));
        }
        finally { if (profile.Role != LaunchRole.Local) process.Dispose(); }
    }

    internal static async Task<LaunchProfile?> ReadServerSnapshotAsync(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            LaunchProfile? profile = System.Text.Json.JsonSerializer.Deserialize<LaunchProfile>(
                await File.ReadAllTextAsync(path).ConfigureAwait(false));
            if (profile is not null) LaunchProfileStore.Validate(profile);
            return profile;
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidDataException)
        { return null; }
    }

    internal static async Task WriteServerSnapshotAsync(string path, LaunchProfile profile)
    {
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, System.Text.Json.JsonSerializer.Serialize(profile)).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static async Task StopOwnedServerAsync()
    {
        if (_ownedServer is not { } process) return;
        _ownedShutdown?.Set();
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            process.Dispose();
            _ownedServer = null;
            _ownedShutdown?.Dispose();
            _ownedShutdown = null;
        }
    }

    private static async Task WatchOwnerAsync(CancellationTokenSource lifetime)
    {
        if (_parentProcessId is not int parentId || _shutdownEventName is null) return;
        try
        {
            using Process parent = Process.GetProcessById(parentId);
            using EventWaitHandle shutdown = EventWaitHandle.OpenExisting(_shutdownEventName);
            while (!parent.HasExited && !shutdown.WaitOne(0))
                await Task.Delay(200, lifetime.Token).ConfigureAwait(false);
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (exception is ArgumentException or WaitHandleCannotBeOpenedException)
        { await lifetime.CancelAsync().ConfigureAwait(false); }
    }

    private static async Task<bool> ProbeAsync(AgentApiClient api, LaunchProfile profile)
    {
        try
        {
            AgentSettingsResponse settings = await api.GetSettingsAsync().ConfigureAwait(true);
            AgentIdentity identity = AgentIdentity.Load(ServerPaths(profile).MachineSettingsDirectory, profile.Training);
            if (settings.ServerId != identity.Id || settings.IsTraining != profile.Training)
                throw new InvalidOperationException(UiText.Get("ProductPortOccupied"));
            return true;
        }
        catch (HttpRequestException exception) when (exception.StatusCode is not null)
        { throw new InvalidOperationException(UiText.Get("ProductPortOccupied"), exception); }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException) { return false; }
    }

    private static string ServerStopEventName(LaunchProfile profile) => "Local\\CWCopilot-server-" +
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(Root).ToUpperInvariant() + "/" + profile.Id)));

    private static bool CanOpenStationLock(LaunchProfile profile)
    {
        try
        {
            using FileStream probe = new(Path.Combine(ServerPaths(profile).MachineSettingsDirectory, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }

    private static async Task WatchServerStopAsync(EventWaitHandle stop, CancellationTokenSource lifetime)
    {
        try
        {
            while (!stop.WaitOne(0)) await Task.Delay(200, lifetime.Token).ConfigureAwait(false);
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    public static async Task RunServerAsync()
    {
        LaunchProfile profile = Profile ?? throw new InvalidOperationException(UiText.Get("ProductServerProfileRequired"));
        if (profile.Role == LaunchRole.Client) throw new InvalidOperationException(UiText.Get("ProductClientCannotHost"));
        LaunchProfileStore.Validate(profile);
        string? token = ReadLocalToken(profile);
        string? networkToken = ReadToken(profile);
        if (profile.AllowNetwork && profile.AccessMode != LaunchAccessMode.TrustedNetwork && (networkToken is null || networkToken.Length < 32))
            throw new InvalidOperationException(UiText.Get("ProductNetworkCodeRequired"));
        CWCopilotDataPaths paths = ServerPaths(profile);
        Directory.CreateDirectory(paths.MachineSettingsDirectory);
        using FileStream stationLock = new(Path.Combine(paths.MachineSettingsDirectory, "server.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        await AiSettingsMigration.ImportIfMissingAsync(
            Path.Combine(Root, "clients", profile.Id, "settings", "ai.json"), paths.MachineSettingsDirectory)
            .ConfigureAwait(false);
        using EventWaitHandle serverStop = new(false, EventResetMode.ManualReset, ServerStopEventName(profile));
        serverStop.Reset();
        await WriteServerSnapshotAsync(Path.Combine(paths.MachineSettingsDirectory, "server-profile.json"), profile).ConfigureAwait(false);
        if (profile.Training && !File.Exists(Path.Combine(paths.MachineSettingsDirectory, "station-profiles.json")) &&
            !File.Exists(Path.Combine(paths.MachineSettingsDirectory, "operator.json")))
            await new OperatorProfileStore(Path.Combine(paths.MachineSettingsDirectory, "operator.json"))
                .SaveAsync(new OperatorProfile("XX0TEST")).ConfigureAwait(false);
        bool allInterfaces = profile.AllowNetwork && profile.NetworkAddress is null;
        AgentOptions options = new(new Uri($"http://{(allInterfaces ? "[::]" : "127.0.0.1")}:{profile.Port}"))
        {
            AutomaticReceive = profile.AutomaticReceive && !profile.Training && profile.Role != LaunchRole.Client && !profile.MonitorOnly,
            AutomaticTxCapabilityEnabled = true,
            RemoteAccessEnabled = true,
            AccessToken = token,
            RobotAccessToken = networkToken,
            AdditionalListenUri = profile.AllowNetwork && !allInterfaces ? new UriBuilder("http", profile.NetworkAddress!, profile.Port).Uri : null,
            PasswordlessOnAllNetworkInterfaces = allInterfaces && profile.AccessMode == LaunchAccessMode.TrustedNetwork,
            PasswordlessOnLoopback = profile.AccessMode == LaunchAccessMode.TrustedNetwork,
            PasswordlessListenAddress = profile.AllowNetwork && profile.AccessMode == LaunchAccessMode.TrustedNetwork ? profile.NetworkAddress : null,
            PasswordlessRole = profile.NetworkMonitorOnly ? AgentAccessRole.Monitor : AgentAccessRole.Robot,
            PasswordlessLoopbackRole = profile.MonitorOnly ? AgentAccessRole.Monitor : null,
            HostedWebEnabled = false,
            TrayEnabled = profile.Role == LaunchRole.Server,
            ProductProfileId = profile.Id,
            ProductDataRoot = Root,
            BrowserHostName = LaunchProfileStore.NormalizeBrowserHostName(profile.BrowserHostName),
            LocalMonitorAccessToken = token is null ? null : CreateMonitorToken(token),
            MonitorAccessToken = profile.MonitorCredentialId is { } monitorId
                ? LaunchAccessSecret.Encode(profile.AccessMode, Credentials.Read(monitorId))
                : profile.AccessMode == LaunchAccessMode.Token && networkToken is not null ? CreateMonitorToken(networkToken) : null
        };
        await using RustDeskHttpRelay? trainingRelay = StartTrainingRoomRelay(profile);
        TrainingStationOptions? training = profile.Training
            ? new(profile.Id, trainingRelay?.LocalUri ?? new Uri(profile.HostsTrainingRoom ? $"http://127.0.0.1:{profile.Port}" : profile.RoomUrl!), profile.HostsTrainingRoom ? token : ReadRoomToken(profile), profile.HostsTrainingRoom)
            : null;
        await using var app = await AgentHostApplication.CreateAsync([], paths, options, training).ConfigureAwait(false);
        using CancellationTokenSource lifetime = new();
        Task alerts = profile.ServerAlerts && !profile.Training
            ? Notifications.ServerAlerts.RunAsync(app.Services.GetRequiredService<AgentEventHub>(),
                Path.Combine(Root, "clients", profile.Id, "settings", "notifications.json"), lifetime.Token)
            : Task.CompletedTask;
        Task ownerWatch = WatchOwnerAsync(lifetime);
        Task serverStopWatch = WatchServerStopAsync(serverStop, lifetime);
        Task updateWatch = Updates.UpdateBootstrap.WatchServerAsync(app.Services.GetRequiredService<AgentTransmissionGuard>(),
            app.Services.GetRequiredService<Icom7100AgentRadioSession>(), lifetime);
        try { await app.RunAsync(lifetime.Token).ConfigureAwait(false); }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            await ownerWatch.ConfigureAwait(false);
            await serverStopWatch.ConfigureAwait(false);
            await updateWatch.ConfigureAwait(false);
            await alerts.ConfigureAwait(false);
        }
    }

    internal static RustDeskHttpRelay? StartTrainingRoomRelay(LaunchProfile profile) =>
        profile.Training && profile.Role != LaunchRole.Client && !profile.HostsTrainingRoom &&
        profile.RustDeskCompatibilityRelay is true
            ? RustDeskHttpRelay.Start(LaunchProfileStore.ValidateOrigin(profile.RoomUrl!)) : null;

    public static string CreateCredential()
    {
        string id = Guid.NewGuid().ToString("N");
        Credentials.Save(id, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        return id;
    }

    public static string CreateMonitorToken(string token) => Convert.ToHexString(
        HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token), "CWCopilot monitor"u8.ToArray()));
}
