using System.Net;
using CWCopilot.Agent;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class LaunchAccessTests
{
    [Fact]
    public void LocalActivityMonitorKeepsReadOnlyAccessIndependentlyOfNetworkOperator()
    {
        AgentOptions options = new(new("http://[::]:7310"))
        {
            PasswordlessOnAllNetworkInterfaces = true,
            PasswordlessOnLoopback = true,
            PasswordlessRole = AgentAccessRole.Robot,
            PasswordlessLoopbackRole = AgentAccessRole.Monitor
        };
        Assert.Equal(AgentAccessRole.Monitor, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Loopback));
        Assert.Equal(AgentAccessRole.Monitor, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Loopback.MapToIPv6()));
        Assert.Equal(AgentAccessRole.Robot, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("2001:db8::7f00:1")));
    }
    [Theory]
    [InlineData(LaunchAccessMode.Password)]
    [InlineData(LaunchAccessMode.TrustedNetwork)]
    [InlineData(LaunchAccessMode.Token)]
    public void AnyConnectionIsValidForEveryAccessMethod(LaunchAccessMode mode)
    {
        LaunchProfileStore.Validate(new() { Name = "Test station", Role = LaunchRole.Server, AllowNetwork = true, AccessMode = mode });
    }

    [Theory]
    [InlineData(AgentAccessRole.Robot)]
    [InlineData(AgentAccessRole.Monitor)]
    public void AnyNetworkTrustAcceptsNewDestinationsButKeepsLocalCredentials(AgentAccessRole role)
    {
        AgentOptions options = new(new("http://[::]:7310"))
        { PasswordlessOnAllNetworkInterfaces = true, PasswordlessRole = role };
        Assert.Equal(role, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("192.0.2.10")));
        Assert.Equal(role, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("198.51.100.20")));
        Assert.Equal(role, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("2001:db8::2")));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Loopback));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, null, IPAddress.IPv6Loopback));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, "wrong", IPAddress.Parse("192.0.2.10")));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options with { PasswordlessOnAllNetworkInterfaces = false }, null, IPAddress.Parse("192.0.2.10")));
    }

    [Fact]
    public void OrdinaryPasswordsSupportUnicodeAndSeparateMonitorRights()
    {
        string password = "synthetic-пароль-123";
        string? token = LaunchAccessSecret.Encode(LaunchAccessMode.Password, password);
        AgentOptions options = new(new("http://127.0.0.1:7310"))
        {
            RobotAccessToken = token,
            MonitorAccessToken = LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Наблюдатель")
        };
        Assert.NotEqual(password, token);
        Assert.Equal(AgentAccessRole.Robot, AgentAccessAuthenticator.Authenticate(options,
            LaunchAccessSecret.Encode(LaunchAccessMode.Password, password)));
        Assert.Equal(AgentAccessRole.Monitor, AgentAccessAuthenticator.Authenticate(options,
            LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Наблюдатель")));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, LaunchAccessSecret.Encode(LaunchAccessMode.Password, "Другой пароль")));
        Assert.Null(LaunchAccessSecret.Encode(LaunchAccessMode.TrustedNetwork, password));
    }

    [Theory]
    [InlineData(AgentAccessRole.Monitor)]
    [InlineData(AgentAccessRole.Robot)]
    public void PasswordlessAccessIsRestrictedToExplicitDestinationInterface(AgentAccessRole role)
    {
        // Адреса из документального диапазона; сетевые подключения не создаются.
        AgentOptions options = new(new("http://127.0.0.1:7310"))
        { PasswordlessListenAddress = "192.0.2.10", PasswordlessRole = role };
        Assert.Equal(role, AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("192.0.2.10")));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("192.0.2.11")));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Loopback));
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, "wrong-password", IPAddress.Parse("192.0.2.10")));
        Assert.Throws<InvalidDataException>(() => LaunchProfileStore.Validate(new()
        { AllowNetwork = true, AccessMode = LaunchAccessMode.TrustedNetwork, NetworkAddress = "0.0.0.0" }));
    }
}
