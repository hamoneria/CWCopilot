using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Updates;

namespace CWCopilot.Desktop.Updates;

public sealed record UpdateTicket(string Executable, string? Package, bool Rollback, int ParentProcessId,
    string DataRoot, string? ProfileId, bool Restart = true, int WaitSeconds = 90, string? InterfaceLanguage = null);
public enum UpdateStage { WaitingForWindow, Verifying, WaitingForInstances, Installing, Completed, Failed }
public sealed record UpdateProgress(UpdateStage Stage, string? Reason = null);

public static class UpdateBootstrap
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Start(string? package, bool rollback)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException(UiText.Get("UpdateExecutableUnknown"));
        if (!ProductBuild.IsSingleFile() || !Path.GetFileName(executable).Equals("CWCopilot.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UiText.Get("UpdateSingleExeOnly"));
        ProcessStartInfo start = Prepare(new(executable, package, rollback, Environment.ProcessId,
            ProductLaunchContext.Root, ProductLaunchContext.Profile?.Id,
            InterfaceLanguage: CultureInfo.CurrentUICulture.TwoLetterISOLanguageName), ReleaseTrust.PublicKey);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException(UiText.Get("UpdateHelperStartFailed"));
    }

    internal static ProcessStartInfo Prepare(UpdateTicket ticket, ReadOnlySpan<byte> trustedPublicKey)
    {
        string executable = ticket.Executable;
        string? package = ticket.Package;
        UpdateInstaller.EnsureInstallationPath(executable);
        if (ticket.Rollback)
            _ = UpdateInstaller.FindPrevious(executable, trustedPublicKey) ?? throw new InvalidOperationException(UiText.Get("UpdatePreviousUnavailable"));
        else
        {
            VerifiedUpdate verified = SignedUpdatePackage.Verify(package!, trustedPublicKey);
            if (!SignedUpdatePackage.HashFile(executable).Equals(verified.Manifest.BaseSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(UiText.Get("UpdateBaseMismatch"));
        }
        string pending = Path.Combine(Path.GetDirectoryName(executable)!, ".cwupdates", "pending", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pending);
        string? stagedPackage = package is null ? null : Path.Combine(pending, "release.cwupdate");
        if (stagedPackage is not null) File.Copy(package!, stagedPackage);
        string helper = Path.Combine(pending, "CWCopilot.exe");
        File.Copy(executable, helper);
        string ticketPath = Path.Combine(pending, "ticket.json");
        File.WriteAllBytes(ticketPath, JsonSerializer.SerializeToUtf8Bytes(ticket with { Package = stagedPackage }, Json));
        ProcessStartInfo start = new(helper) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = pending };
        start.ArgumentList.Add("--apply-update"); start.ArgumentList.Add(ticketPath);
        return start;
    }

    public static int Run(string ticketPath)
    {
        if (new FileInfo(ticketPath).Length > 16384) return 1;
        UpdateTicket ticket = JsonSerializer.Deserialize<UpdateTicket>(File.ReadAllBytes(ticketPath), Json)
            ?? throw new InvalidDataException(UiText.Get("UpdateRequestEmpty"));
        if (!ticket.Restart) return ApplyAsync(ticketPath).GetAwaiter().GetResult();
        UiText.ApplyLanguage(ticket.InterfaceLanguage is "ru" or "en" or "de" ? ticket.InterfaceLanguage : "system");
        System.Windows.Application application = new();
        UpdateProgressWindow window = new();
        int result = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                result = await ApplyAsync(ticketPath, new Progress<UpdateProgress>(window.Report)).ConfigureAwait(true);
                if (result == 0)
                {
                    window.Report(new(UpdateStage.Completed));
                    await Task.Delay(600).ConfigureAwait(true);
                    window.Finish();
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or CryptographicException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { window.Report(new(UpdateStage.Failed, "file-access")); }
        };
        application.Run(window);
        return result;
    }

    public static Task<int> ApplyAsync(string ticketPath, IProgress<UpdateProgress>? progress = null) =>
        ApplyAsync(ticketPath, ReleaseTrust.PublicKey, Process.Start, progress);

    internal static async Task<int> ApplyAsync(string ticketPath, byte[] trustedPublicKey,
        Func<ProcessStartInfo, Process?> startProcess, IProgress<UpdateProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(startProcess);
        if (new FileInfo(ticketPath).Length > 16384) return 1;
        UpdateTicket ticket = JsonSerializer.Deserialize<UpdateTicket>(await File.ReadAllBytesAsync(ticketPath).ConfigureAwait(false), Json)
            ?? throw new InvalidDataException(UiText.Get("UpdateRequestEmpty"));
        string updates = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ticket.Executable))!, ".cwupdates");
        UpdateInstaller.EnsureInstallationPath(ticket.Executable);
        string parent = Path.GetDirectoryName(Path.GetFullPath(ticketPath))!;
        if (!parent.StartsWith(updates + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(ticket.Executable).Equals("CWCopilot.exe", StringComparison.OrdinalIgnoreCase) ||
            ticket.Package is not null && !Path.GetFullPath(ticket.Package).StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(UiText.Get("UpdateRequestInvalid"));
        bool ownerExited = false;
        string outcome = "failed";
        EventWaitHandle? request = null;
        try
        {
            progress?.Report(new(UpdateStage.WaitingForWindow));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(Math.Clamp(ticket.WaitSeconds, 1, 90)));
            try
            {
                using Process owner = Process.GetProcessById(ticket.ParentProcessId);
                await owner.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (ArgumentException) { }
            ownerExited = true;
            progress?.Report(new(UpdateStage.Verifying));
            // Повторная проверка в помощнике выполняется до запроса остановки серверов.
            if (ticket.Rollback)
                _ = UpdateInstaller.FindPrevious(ticket.Executable, trustedPublicKey) ?? throw new InvalidOperationException(UiText.Get("UpdatePreviousUnavailable"));
            else
            {
                VerifiedUpdate update = SignedUpdatePackage.Verify(ticket.Package!, trustedPublicKey);
                if (!SignedUpdatePackage.HashFile(ticket.Executable).Equals(update.Manifest.BaseSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(UiText.Get("UpdateBaseMismatch"));
            }
            request = new(false, EventResetMode.ManualReset, SignalName(ticket.Executable));
            request.Set();
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try
                {
                    // Ни один процесс не завершается принудительно: ждём освобождения установленного EXE.
                    using (FileStream available = new(ticket.Executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                }
                catch (IOException)
                {
                    progress?.Report(new(UpdateStage.WaitingForInstances));
                    await Task.Delay(500, deadline.Token).ConfigureAwait(false); continue;
                }
                progress?.Report(new(UpdateStage.Installing));
                if (ticket.Rollback) UpdateInstaller.RollBack(ticket.Executable, trustedPublicKey);
                else UpdateInstaller.Install(ticket.Executable, ticket.Package!, trustedPublicKey);
                outcome = ticket.Rollback ? "rolled-back" : "installed";
                progress?.Report(new(UpdateStage.Completed));
                break;
            }
            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or CryptographicException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            progress?.Report(new(UpdateStage.Failed, exception switch
            {
                OperationCanceledException => "timeout",
                UnauthorizedAccessException => "permission",
                InvalidDataException or CryptographicException or JsonException => "verification",
                _ => "file-access"
            }));
            return 1;
        }
        finally
        {
            request?.Reset(); request?.Dispose();
            File.WriteAllBytes(Path.Combine(updates, "last-result.json"), JsonSerializer.SerializeToUtf8Bytes(new { Outcome = outcome, AtUtc = DateTimeOffset.UtcNow }, Json));
            if (ownerExited && ticket.Restart)
            {
                ProcessStartInfo restart = new(ticket.Executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(ticket.Executable) };
                if (ticket.ProfileId is not null) { restart.ArgumentList.Add("--launch-profile"); restart.ArgumentList.Add(ticket.ProfileId); }
                restart.ArgumentList.Add("--data-root"); restart.ArgumentList.Add(ticket.DataRoot);
                using Process? process = startProcess(restart);
            }
        }
    }

    public static async Task WatchServerAsync(AgentTransmissionGuard transmissionGuard,
        Icom7100AgentRadioSession radio, CancellationTokenSource lifetime)
    {
        string? executable = Environment.ProcessPath;
        if (executable is null || !Path.GetFileName(executable).Equals("CWCopilot.exe", StringComparison.OrdinalIgnoreCase)) return;
        using EventWaitHandle request = new(false, EventResetMode.ManualReset, SignalName(executable));
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                if (request.WaitOne(0) && transmissionGuard.TryBeginShutdown(radio.TryBeginShutdown))
                { await lifetime.CancelAsync().ConfigureAwait(false); return; }
                await Task.Delay(200, lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private static string SignalName(string executable) => "Local\\CWCopilot-update-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(executable).ToUpperInvariant())));

    public static int CreatePackage(string[] args)
    {
        if (args.Length != 7) throw new ArgumentException("--make-update <base.exe> <new.exe> <package.cwupdate> <base-version> <new-version> <private-key>");
        byte[] key = File.ReadAllBytes(args[6]);
        try
        {
            SignedUpdatePackage.Create(args[1], args[2], args[3], args[4], args[5], key);
            SignedUpdatePackage.Verify(args[3], ReleaseTrust.PublicKey);
            return 0;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
