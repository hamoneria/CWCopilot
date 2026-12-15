namespace CWCopilot.Agent;

public static class AgentAccessAuthenticator
{
    public static AgentAccessRole? Authenticate(AgentOptions options, string? suppliedToken, System.Net.IPAddress? localAddress = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        AgentAccessRole? granted = null;
        if (localAddress?.IsIPv4MappedToIPv6 == true) localAddress = localAddress.MapToIPv4();
        if (string.IsNullOrEmpty(suppliedToken) && localAddress is not null && options.PasswordlessOnLoopback &&
            System.Net.IPAddress.IsLoopback(localAddress))
            return options.PasswordlessLoopbackRole ?? options.PasswordlessRole;
        if (string.IsNullOrEmpty(suppliedToken) && localAddress is not null &&
            options.PasswordlessOnAllNetworkInterfaces &&
            !System.Net.IPAddress.IsLoopback(localAddress))
            return options.PasswordlessRole;
        if (string.IsNullOrEmpty(suppliedToken) && localAddress is not null &&
            System.Net.IPAddress.TryParse(options.PasswordlessListenAddress, out var allowed) &&
            !allowed.Equals(System.Net.IPAddress.Any) && !System.Net.IPAddress.IsLoopback(allowed) &&
            (allowed.IsIPv4MappedToIPv6 ? allowed.MapToIPv4() : allowed).Equals(localAddress)) return options.PasswordlessRole;
        Match(options.LocalMonitorAccessToken, AgentAccessRole.Monitor);
        Match(options.MonitorAccessToken, AgentAccessRole.Monitor);
        Match(options.ViewerAccessToken, AgentAccessRole.Viewer);
        Match(options.OperatorAccessToken, AgentAccessRole.Operator);
        Match(options.RobotAccessToken, AgentAccessRole.Robot);
        Match(options.AccessToken, AgentAccessRole.Robot);
        return granted;

        void Match(string? expectedToken, AgentAccessRole role)
        {
            if (!string.IsNullOrWhiteSpace(expectedToken) &&
                AgentAccessTokenValidator.IsAuthorized(expectedToken, suppliedToken) &&
                (granted is null || role > granted))
            {
                granted = role;
            }
        }
    }
}
