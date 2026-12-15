using CWCopilot.SimulatorHost;

SimulatorHostOptions options = SimulatorHostOptions.Parse(args);
Console.WriteLine("CWCopilot Simulator - SIMULATION ONLY");
Console.WriteLine($"Listening on {options.ListenUri}");
Console.WriteLine("Virtual Ether is ready; it does not create or control stations.");
Console.WriteLine(
    options.AllowLan
        ? "Network access enabled; no physical TX path exists."
        : "Loopback only.");
if (options.ParentProcessId is int parentProcessId)
{
    Console.WriteLine($"Stopping automatically with parent process {parentProcessId}.");
}

WebApplication app = SimulatorHostApplication.CreateEther(args, options);
await app.RunAsync().ConfigureAwait(false);
