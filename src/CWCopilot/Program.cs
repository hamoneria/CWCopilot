using System.IO;
using CWCopilot.Cli;
using CWCopilot.Desktop;

namespace CWCopilot;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.FirstOrDefault() == "--apply-update" && args.Length == 2)
                return CWCopilot.Desktop.Updates.UpdateBootstrap.Run(args[1]);
            if (args.FirstOrDefault() == "--make-update")
                return CWCopilot.Desktop.Updates.UpdateBootstrap.CreatePackage(args);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or
            System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(CWCopilot.Runtime.Diagnostics.DiagnosticTextSanitizer.Sanitize(exception.Message));
            return 1;
        }
        if (args.FirstOrDefault() == "--version")
        {
            Console.WriteLine(CWCopilot.Storage.Updates.ProductBuild.Current.Version);
            Console.WriteLine(CWCopilot.Storage.Updates.ProductBuild.Current.Sha256);
            return 0;
        }
        if (args.FirstOrDefault() == "--headless")
        {
            using CancellationTokenSource cancellation = new();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            try
            {
                return ProductEntryPoint.RunHeadlessAsync(args[1..],
                    (client, command) => AgentCliCommand.RunAsync(command, Console.Out, client, cancellation.Token)).GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or ArgumentException or TimeoutException)
            {
                Console.Error.WriteLine(CWCopilot.Runtime.Diagnostics.DiagnosticTextSanitizer.Sanitize(exception.Message));
                return 1;
            }
        }
        return ProductEntryPoint.Run(args);
    }
}
