using System.Diagnostics;
using System.Reflection;
using CWCopilot.Desktop;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class LocalServerOwnershipCleanupTests
{
    [Fact]
    public async Task FailedLocalStartupCleanupStopsOnlyItsOwnedProcess()
    {
        string localName = "Local\\CWCopilot-synthetic-local-" + Guid.NewGuid().ToString("N");
        string otherName = "Local\\CWCopilot-synthetic-independent-" + Guid.NewGuid().ToString("N");
        using EventWaitHandle localStop = new(false, EventResetMode.ManualReset, localName);
        using EventWaitHandle independentStop = new(false, EventResetMode.ManualReset, otherName);
        using Process local = StartWaitingProcess(localName);
        using Process localObserver = Process.GetProcessById(local.Id);
        // Удерживаем дескриптор, чтобы Windows вернула код завершения даже после закрытия владельца.
        Assert.False(localObserver.SafeHandle.IsInvalid);
        using Process independent = StartWaitingProcess(otherName);
        FieldInfo processField = typeof(ProductLaunchContext).GetField("_ownedServer", BindingFlags.NonPublic | BindingFlags.Static)!;
        FieldInfo signalField = typeof(ProductLaunchContext).GetField("_ownedShutdown", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Null(processField.GetValue(null));
        Assert.Null(signalField.GetValue(null));
        processField.SetValue(null, local);
        signalField.SetValue(null, localStop);
        try
        {
            await ProductLaunchContext.StopOwnedServerAsync();
            Assert.True(localObserver.HasExited);
            Assert.Equal(0, localObserver.ExitCode);
            Assert.Null(processField.GetValue(null));
            Assert.Null(signalField.GetValue(null));
            Assert.False(independent.HasExited);
            // Повторная очистка клиента/готового сервера не затрагивает независимый процесс.
            await ProductLaunchContext.StopOwnedServerAsync();
            Assert.False(independent.HasExited);
        }
        finally
        {
            independentStop.Set();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await independent.WaitForExitAsync(deadline.Token);
            if (processField.GetValue(null) is not null) await ProductLaunchContext.StopOwnedServerAsync();
        }
    }

    private static Process StartWaitingProcess(string signalName)
    {
        // Это только проверка владения дочерним процессом; радио, профиль и рабочий стол не запускаются.
        string shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        ProcessStartInfo start = new(shell) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$signal=[Threading.EventWaitHandle]::OpenExisting('" + signalName +
            "'); try { if ($signal.WaitOne(45000)) { exit 0 } else { exit 1 } } finally { $signal.Dispose() }");
        return Process.Start(start)!;
    }
}
