using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Xml.Linq;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Agent.Training;
using CWCopilot.Contracts;
using CWCopilot.SimulatorHost;
using CWCopilot.Storage.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed class VirtualAgentContractVerificationTests
{
    [Fact]
    public async Task TrainingProductExposesEveryProductionAgentV1MethodAndRoute()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-contract-synthetic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            AgentOptions options = new(new Uri("http://127.0.0.1:0"));
            string physicalRoot = Path.Combine(directory, "unstarted-physical");
            string trainingRoot = Path.Combine(directory, "training");
            // Составляем таблицу маршрутов без StartAsync: аппаратные hosted services и устройства не запускаются.
            await using WebApplication production = await AgentHostApplication.CreateAsync([], new(physicalRoot, physicalRoot, true), options);
            await using WebApplication training = await AgentHostApplication.CreateAsync([], new(trainingRoot, trainingRoot, true), options,
                new TrainingStationOptions("synthetic-route-station", options.ListenUri, HostsRoom: true));
            HashSet<string> productionRoutes = ReadApiRoutes(production);
            HashSet<string> trainingRoutes = ReadApiRoutes(training);
            Assert.NotEmpty(productionRoutes);
            Assert.Equal(productionRoutes.Order(StringComparer.Ordinal), trainingRoutes.Order(StringComparer.Ordinal));
            Assert.Contains("GET /api/v1/session", productionRoutes);
            Assert.Contains("GET /api/v1/audio/stream", productionRoutes);
            Assert.Contains("GET /api/v1/settings/ai", productionRoutes);
            Assert.False(production.Services.GetRequiredService<Icom7100AgentRadioSession>().IsConnected);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task LegacyClientTestHostKeepsItsSupportedRoutesAsAProductSubset()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-legacy-contract-synthetic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            AgentOptions options = new(new Uri("http://127.0.0.1:0"));
            await using WebApplication production = await AgentHostApplication.CreateAsync([], new(directory, directory, true), options);
            await using WebApplication legacy = SimulatorHostApplication.Create([], new SimulatorHostOptions(options.ListenUri, AllowLan: false));
            HashSet<string> supportedByClientStand = ReadApiRoutes(legacy);
            HashSet<string> productRoutes = ReadApiRoutes(production);
            Assert.NotEmpty(supportedByClientStand);
            Assert.All(supportedByClientStand, route => Assert.Contains(route, productRoutes));
            Assert.Contains("GET /api/v1/health", supportedByClientStand);
            Assert.Contains("GET /api/v1/events", supportedByClientStand);
            Assert.Contains("POST /api/v1/radio/cw/send", supportedByClientStand);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SimulatorHostHasNoDirectTransitiveSourceOrRuntimeHardwareDependency()
    {
        string root = FindRepositoryRoot();
        string projectPath = Path.Combine(
            root,
            "src",
            "CWCopilot.SimulatorHost",
            "CWCopilot.SimulatorHost.csproj");
        XDocument project = XDocument.Load(projectPath);
        string[] projectReferences = project
            .Descendants()
            .Where(static element => element.Name.LocalName == "ProjectReference")
            .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
            .ToArray();
        string[] forbiddenProjects =
        [
            "CWCopilot.Agent",
            "CWCopilot.Radio",
            "CWCopilot.Audio",
            "CWCopilot.Runtime",
            "CWCopilot.Storage",
            "CWCopilot.Desktop",
            "CWCopilot.Cli"
        ];
        Assert.Contains(
            projectReferences,
            reference => reference.Contains(
                "CWCopilot.Contracts",
                StringComparison.OrdinalIgnoreCase));
        foreach (string reference in projectReferences)
        {
            Assert.DoesNotContain(
                forbiddenProjects,
                forbidden => reference.Contains(
                    forbidden,
                    StringComparison.OrdinalIgnoreCase));
        }
        string[] transitiveProjects = EnumerateProjectReferenceClosure(projectPath)
            .Select(static path => Path.GetFileNameWithoutExtension(path)!)
            .ToArray();
        foreach (string forbidden in forbiddenProjects)
        {
            Assert.DoesNotContain(forbidden, transitiveProjects);
        }

        string[] forbiddenSourceTokens =
        [
            "CWCopilot.Agent",
            "CWCopilot.Radio",
            "CWCopilot.Audio",
            "CWCopilot.Runtime",
            "CWCopilot.Storage",
            "CWCopilot.Desktop",
            "CWCopilot.Cli",
            "System.IO.Ports",
            "NAudio"
        ];
        string simulatorDirectory = Path.GetDirectoryName(projectPath)!;
        foreach (string sourcePath in Directory.EnumerateFiles(
                     simulatorDirectory,
                     "*.cs",
                     SearchOption.AllDirectories))
        {
            string source = File.ReadAllText(sourcePath);
            foreach (string forbidden in forbiddenSourceTokens)
            {
                Assert.DoesNotContain(
                    forbidden,
                    source,
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        string[] forbiddenAssemblies =
        [
            "CWCopilot.Agent",
            "CWCopilot.Radio",
            "CWCopilot.Audio",
            "CWCopilot.Runtime",
            "CWCopilot.Storage",
            "CWCopilot.Desktop",
            "CWCopilot.Cli"
        ];
        string[] runtimeReferences = typeof(SimulatorHostApplication).Assembly
            .GetReferencedAssemblies()
            .Select(static reference => reference.Name ?? string.Empty)
            .ToArray();
        foreach (string forbidden in forbiddenAssemblies)
        {
            Assert.DoesNotContain(forbidden, runtimeReferences);
        }
    }

    [Fact]
    public async Task MultipleViewersObserveWhileExactlyOneControllerOwnsLease()
    {
        await using VirtualAgentTestHost host = await VirtualAgentTestHost.StartAsync();
        using HttpClient viewerOneHttp = host.CreateHttpClient("viewer-one");
        using HttpClient viewerTwoHttp = host.CreateHttpClient("viewer-two");
        using HttpClient controllerHttp = host.CreateHttpClient("controller-one");
        AgentApiClient viewerOne = new(viewerOneHttp, host.BaseAddress);
        AgentApiClient viewerTwo = new(viewerTwoHttp, host.BaseAddress);
        AgentApiClient controller = new(controllerHttp, host.BaseAddress);

        AgentHealthResponse[] health = await Task.WhenAll(
            viewerOne.GetHealthAsync(),
            viewerTwo.GetHealthAsync());
        Assert.All(health, item => Assert.Equal(AgentProtocol.Version, item.ProtocolVersion));

        OperatorLeaseResponse owner = await controller.AcquireLeaseAsync(
            new AcquireOperatorLeaseRequest("Synthetic controller one", 60));
        AgentStatusResponse visibleToSecondViewer = await viewerTwo.GetStatusAsync();
        Assert.Equal(owner.ClientName, visibleToSecondViewer.OperatorLease?.ClientName);

        HttpRequestException conflict = await Assert.ThrowsAsync<HttpRequestException>(
            () => viewerTwo.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("Synthetic controller two", 60)));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        using CancellationTokenSource eventDeadline = new(TimeSpan.FromSeconds(5));
        await using IAsyncEnumerator<AgentEvent> firstEvents = viewerOne
            .WatchEventsAsync(eventDeadline.Token)
            .GetAsyncEnumerator(eventDeadline.Token);
        await using IAsyncEnumerator<AgentEvent> secondEvents = viewerTwo
            .WatchEventsAsync(eventDeadline.Token)
            .GetAsyncEnumerator(eventDeadline.Token);
        Task<AgentEvent> firstDecoded = ReadNextDecodedAsync(
            firstEvents,
            eventDeadline.Token);
        Task<AgentEvent> secondDecoded = ReadNextDecodedAsync(
            secondEvents,
            eventDeadline.Token);
        await Task.Delay(100, eventDeadline.Token);
        using HttpResponseMessage timing = await controllerHttp.PutAsJsonAsync(
            "simulation/timing",
            new SimulationTimingRequest(100),
            eventDeadline.Token);
        timing.EnsureSuccessStatusCode();
        using HttpResponseMessage injection = await controllerHttp.PostAsJsonAsync(
            "simulation/cw",
            new SimulationCwRequest("CQ CQ DE XX1TEST", 18),
            eventDeadline.Token);
        injection.EnsureSuccessStatusCode();
        AgentEvent[] decoded = await Task.WhenAll(firstDecoded, secondDecoded);
        Assert.All(
            decoded,
            item => Assert.Equal("CQ CQ DE XX1TEST", item.DecodedCw?.Text));

        StopResponse stop = await viewerTwo.StopAsync();
        Assert.True(stop.Accepted);
        AgentStatusResponse stopped = await controller.GetStatusAsync();
        Assert.False(stopped.Radio.IsTransmitting);
    }

    [Fact]
    public async Task LocalAndLanEnabledHostsExposeTheSameAgentContract()
    {
        await using VirtualAgentTestHost local = await VirtualAgentTestHost.StartAsync(
            allowLan: false);
        await using VirtualAgentTestHost remote = await VirtualAgentTestHost.StartAsync(
            allowLan: true);
        using HttpClient localHttp = local.CreateHttpClient("local-verifier");
        using HttpClient remoteHttp = remote.CreateHttpClient("remote-verifier");
        AgentApiClient localClient = new(localHttp, local.BaseAddress);
        AgentApiClient remoteClient = new(remoteHttp, remote.BaseAddress);

        AgentHealthResponse localHealth = await localClient.GetHealthAsync();
        AgentHealthResponse remoteHealth = await remoteClient.GetHealthAsync();
        AgentStatusResponse localStatus = await localClient.GetStatusAsync();
        AgentStatusResponse remoteStatus = await remoteClient.GetStatusAsync();

        Assert.Equal(localHealth.ProtocolVersion, remoteHealth.ProtocolVersion);
        Assert.Equal("SIMULATION", localHealth.Status);
        Assert.Equal("SIMULATION", remoteHealth.Status);
        Assert.Equal(localStatus.Radio.Model, remoteStatus.Radio.Model);
        Assert.False(localStatus.Radio.IsTransmitting);
        Assert.False(remoteStatus.Radio.IsTransmitting);
    }

    private static HashSet<string> ReadApiRoutes(WebApplication application)
    {
        return ((IEndpointRouteBuilder)application).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => method + " " + endpoint.RoutePattern.RawText!.TrimEnd('/')))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<AgentEvent> ReadNextDecodedAsync(
        IAsyncEnumerator<AgentEvent> events,
        CancellationToken cancellationToken)
    {
        while (await events.MoveNextAsync().AsTask().WaitAsync(cancellationToken))
        {
            if (events.Current.Type == AgentEventType.CwDecoded)
            {
                return events.Current;
            }
        }

        throw new EndOfStreamException(
            "Virtual Agent SSE ended before the synthetic decoded event.");
    }

    private static HashSet<string> EnumerateProjectReferenceClosure(
        string rootProject)
    {
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        Stack<string> pending = new();
        pending.Push(Path.GetFullPath(rootProject));
        while (pending.TryPop(out string? projectPath))
        {
            if (!visited.Add(projectPath))
            {
                continue;
            }

            XDocument project = XDocument.Load(projectPath);
            string projectDirectory = Path.GetDirectoryName(projectPath)!;
            foreach (string reference in project
                         .Descendants()
                         .Where(static element =>
                             element.Name.LocalName == "ProjectReference")
                         .Select(static element =>
                             element.Attribute("Include")?.Value ?? string.Empty)
                         .Where(static value => !string.IsNullOrWhiteSpace(value)))
            {
                pending.Push(Path.GetFullPath(Path.Combine(projectDirectory, reference)));
            }
        }

        visited.Remove(Path.GetFullPath(rootProject));
        return visited;
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "CWCopilot.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("CWCopilot repository root was not found.");
    }
}

internal sealed class VirtualAgentTestHost : IAsyncDisposable
{
    private readonly WebApplication _application;

    private VirtualAgentTestHost(WebApplication application, Uri baseAddress)
    {
        _application = application;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }

    public static async Task<VirtualAgentTestHost> StartAsync(bool allowLan = false)
    {
        // Kestrel cannot dynamically bind port zero to 0.0.0.0 on all supported
        // Windows versions. The loopback bind exercises the same HTTP pipeline;
        // AllowLan remains part of the host configuration under test.
        SimulatorHostOptions options = new(
            new Uri("http://127.0.0.1:0"),
            AllowLan: allowLan);
        WebApplication application = SimulatorHostApplication.Create([], options);
        await application.StartAsync();
        IServer server = application.Services.GetRequiredService<IServer>();
        IServerAddressesFeature? addresses =
            server.Features.Get<IServerAddressesFeature>();
        Uri boundAddress = new(Assert.Single(addresses?.Addresses ?? []));
        return new VirtualAgentTestHost(application, boundAddress);
    }

    public HttpClient CreateHttpClient(string clientInstance)
    {
        HttpClient client = new() { BaseAddress = BaseAddress };
        client.DefaultRequestHeaders.Add(
            AgentProtocol.ClientInstanceHeaderName,
            clientInstance);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _application.StopAsync();
        await _application.DisposeAsync();
    }
}
