using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace CWCopilot.Desktop;

internal sealed record DesktopWindowPlacement(
    double Left,
    double Top,
    double Width,
    double Height,
    bool Maximized);

internal static class DesktopWindowPlacementPolicy
{
    public static DesktopWindowPlacement Clamp(
        DesktopWindowPlacement placement,
        Rect workArea,
        double minimumWidth,
        double minimumHeight,
        double defaultWidth,
        double defaultHeight)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (workArea.IsEmpty ||
            !IsFinite(workArea.Left) ||
            !IsFinite(workArea.Top) ||
            !IsFinite(workArea.Width) ||
            !IsFinite(workArea.Height) ||
            workArea.Width <= 0 ||
            workArea.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(workArea),
                "A finite, non-empty work area is required.");
        }

        double effectiveMinimumWidth = Math.Min(
            Math.Max(1, minimumWidth),
            workArea.Width);
        double effectiveMinimumHeight = Math.Min(
            Math.Max(1, minimumHeight),
            workArea.Height);
        double width = ClampDimension(
            placement.Width,
            defaultWidth,
            effectiveMinimumWidth,
            workArea.Width);
        double height = ClampDimension(
            placement.Height,
            defaultHeight,
            effectiveMinimumHeight,
            workArea.Height);
        double defaultLeft = workArea.Left + ((workArea.Width - width) / 2);
        double defaultTop = workArea.Top + ((workArea.Height - height) / 2);
        double left = Math.Clamp(
            IsFinite(placement.Left) ? placement.Left : defaultLeft,
            workArea.Left,
            workArea.Right - width);
        double top = Math.Clamp(
            IsFinite(placement.Top) ? placement.Top : defaultTop,
            workArea.Top,
            workArea.Bottom - height);

        return placement with
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height
        };
    }

    private static double ClampDimension(
        double value,
        double fallback,
        double minimum,
        double maximum)
    {
        double candidate = IsFinite(value) && value > 0
            ? value
            : fallback;
        if (!IsFinite(candidate) || candidate <= 0)
        {
            candidate = minimum;
        }

        return Math.Clamp(candidate, minimum, maximum);
    }

    private static bool IsFinite(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value);
}

internal sealed class DesktopWindowPlacementStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };
    private readonly string _filePath;

    public DesktopWindowPlacementStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
    }

    public DesktopWindowPlacement? Load()
    {
        try
        {
            return File.Exists(_filePath)
                ? JsonSerializer.Deserialize<DesktopWindowPlacement>(
                    File.ReadAllText(_filePath),
                    JsonOptions)
                : null;
        }
        catch (Exception exception) when (exception is
            IOException or
            UnauthorizedAccessException or
            JsonException or
            NotSupportedException)
        {
            return null;
        }
    }

    public bool TrySave(DesktopWindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        string? directory = Path.GetDirectoryName(_filePath);
        string temporaryPath = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(placement, JsonOptions));
            File.Move(temporaryPath, _filePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is
            IOException or
            UnauthorizedAccessException or
            NotSupportedException)
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception exception) when (exception is
                IOException or
                UnauthorizedAccessException)
            {
                // A stale temporary placement file is harmless.
            }
        }
    }
}

internal static class DesktopWindowWorkArea
{
    private const uint MonitorDefaultToNearest = 2;

    public static Rect Get(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
        {
            return SystemParameters.WorkArea;
        }

        nint monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
        {
            return SystemParameters.WorkArea;
        }

        Point topLeft = new(info.Work.Left, info.Work.Top);
        Point bottomRight = new(info.Work.Right, info.Work.Bottom);
        if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
        {
            topLeft = target.TransformFromDevice.Transform(topLeft);
            bottomRight = target.TransformFromDevice.Transform(bottomRight);
        }

        return new Rect(topLeft, bottomRight);
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(
        nint windowHandle,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        nint monitorHandle,
        ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
