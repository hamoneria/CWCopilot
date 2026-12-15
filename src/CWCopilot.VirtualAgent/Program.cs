using CWCopilot.VirtualAgent;

VirtualAgentOptions options = VirtualAgentOptions.Parse(args);
Console.WriteLine("CWCopilot Virtual Agent - NO HARDWARE ACCESS");
Console.WriteLine($"Station: {options.StationId}");
Console.WriteLine($"Listening on {options.ListenUri}");
Console.WriteLine($"Virtual Ether: {options.EtherUri}");
Console.WriteLine("Settings and logbook use this Virtual Agent's private data root.");

WebApplication app = VirtualAgentHostApplication.Create(args, options);
await app.RunAsync().ConfigureAwait(false);
