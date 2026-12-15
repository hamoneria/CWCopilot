using System.Diagnostics;
using System.Globalization;

namespace CWCopilot.Agent;

internal static class AgentProcessStartup
{
    private const string WaitArgument = "--wait-for-process";

    public static void WaitForPreviousInstance(IReadOnlyList<string> args)
    {
        for (int index = 0; index + 1 < args.Count; index++)
        {
            if (!args[index].Equals(WaitArgument, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(
                    args[index + 1],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int processId) ||
                processId == Environment.ProcessId)
            {
                continue;
            }

            try
            {
                using Process previous = Process.GetProcessById(processId);
                previous.WaitForExit(30_000);
            }
            catch (ArgumentException)
            {
                // The previous Agent has already exited.
            }

            return;
        }
    }
}
