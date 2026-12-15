using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace CWCopilot.Desktop;

internal sealed class LocalProfileInstance : IDisposable
{
    private readonly FileStream? _guard;
    private readonly EventWaitHandle? _activate;
    private DispatcherTimer? _timer;
    private bool _disposed;
    public bool IsOwner { get; }
    public bool OwnerHasWindow { get; }

    public LocalProfileInstance(string root, string profileId, bool headless = false)
    {
        string identity = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant() + "/" + profileId)));
        string eventName = "Local\\CWCopilot-local-ui-" + identity + "-activate";
        string directory = Path.Combine(root, "settings");
        Directory.CreateDirectory(directory);
        try
        {
            _guard = new FileStream(Path.Combine(directory, "local-instance-" + identity + ".lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            _guard.SetLength(0);
            _guard.Write(Encoding.UTF8.GetBytes(headless ? "headless" : "gui"));
            _guard.Flush();
            IsOwner = true;
            OwnerHasWindow = !headless;
            if (!headless) _activate = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
        {
            try
            {
                _activate = EventWaitHandle.OpenExisting(eventName);
                OwnerHasWindow = true;
                if (!headless) _activate.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
        }
        catch
        {
            _guard?.Dispose();
            _activate?.Dispose();
            throw;
        }
    }

    public void Attach(Window window)
    {
        if (!IsOwner || _activate is null || _timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) =>
        {
            if (!_activate.WaitOne(0)) return;
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        };
        window.Closed += (_, _) => _timer.Stop();
        _timer.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Stop();
        _activate?.Dispose();
        _guard?.Dispose();
    }
}
