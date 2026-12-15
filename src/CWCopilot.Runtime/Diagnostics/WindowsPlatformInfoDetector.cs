using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace CWCopilot.Runtime.Diagnostics;

public static class WindowsPlatformInfoDetector
{
    private const int FirstWindows10Build = 10_240;
    private const int FirstWindows11Build = 22_000;

    public static WindowsPlatformInfo Detect()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new WindowsPlatformInfo(
                IsWindows: false,
                IsSupported: false,
                DiagnosticTextSanitizer.Sanitize(RuntimeInformation.OSDescription));
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                writable: false);
            string? productName = key?.GetValue("ProductName") as string;
            string? displayVersion = key?.GetValue("DisplayVersion") as string;
            string? buildText = key?.GetValue("CurrentBuildNumber") as string;

            if (TryGetNativeVersion(out Version nativeVersion))
            {
                int nativeBuild = nativeVersion.Build;
                bool nativeSupported = nativeVersion.Major >= 10 &&
                    nativeBuild >= FirstWindows10Build;
                bool compatibilityReport = !nativeSupported &&
                    IsModernDisplayVersion(displayVersion);
                bool effectiveSupported = nativeSupported || compatibilityReport;
                string nativeProductName = nativeSupported
                    ? nativeBuild >= FirstWindows11Build
                        ? "Microsoft Windows 11"
                        : "Microsoft Windows 10"
                    : displayVersion is "20H2" or "21H1"
                        ? "Microsoft Windows 10"
                        : "Microsoft Windows 10 or 11";
                string effectiveBuild = compatibilityReport
                    ? $"{nativeBuild} (compatibility report; actual build unavailable)"
                    : nativeBuild.ToString(CultureInfo.InvariantCulture);
                string nativeDescription = BuildDescription(
                    nativeProductName,
                    displayVersion,
                    effectiveBuild);
                return new WindowsPlatformInfo(
                    IsWindows: true,
                    IsSupported: effectiveSupported,
                    DiagnosticTextSanitizer.Sanitize(nativeDescription));
            }

            bool hasBuild = int.TryParse(
                buildText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int buildNumber);
            bool supported = hasBuild && buildNumber >= FirstWindows10Build;
            string description = BuildDescription(productName, displayVersion, buildText);

            return new WindowsPlatformInfo(
                IsWindows: true,
                IsSupported: supported,
                DiagnosticTextSanitizer.Sanitize(description));
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException)
        {
            string fallback = DiagnosticTextSanitizer.Sanitize(RuntimeInformation.OSDescription);
            bool supported = Environment.OSVersion.Version.Major >= 10;
            return new WindowsPlatformInfo(IsWindows: true, supported, fallback);
        }
    }

    private static string BuildDescription(
        string? productName,
        string? displayVersion,
        string? buildNumber)
    {
        string name = string.IsNullOrWhiteSpace(productName) ? "Microsoft Windows" : productName;
        string version = string.IsNullOrWhiteSpace(displayVersion) ? "unknown version" : displayVersion;
        string build = string.IsNullOrWhiteSpace(buildNumber) ? "unknown build" : buildNumber;
        return $"{name}, {version}, build {build}";
    }

    private static bool IsModernDisplayVersion(string? displayVersion) =>
        displayVersion is { Length: 4 } &&
        char.IsAsciiDigit(displayVersion[0]) &&
        char.IsAsciiDigit(displayVersion[1]) &&
        displayVersion[2] == 'H' &&
        displayVersion[3] is '1' or '2' &&
        ((displayVersion[0] - '0') * 10) + (displayVersion[1] - '0') >= 20;

    private static bool TryGetNativeVersion(out Version version)
    {
        if (!NativeLibrary.TryLoad("ntdll.dll", out nint libraryHandle))
        {
            version = null!;
            return false;
        }

        RtlOsVersionInfo info = new()
        {
            Size = (uint)Marshal.SizeOf<RtlOsVersionInfo>(),
            ServicePack = string.Empty
        };

        int status;
        try
        {
            nint procedure = NativeLibrary.GetExport(libraryHandle, "RtlGetVersion");
            RtlGetVersionDelegate getVersion =
                Marshal.GetDelegateForFunctionPointer<RtlGetVersionDelegate>(procedure);
            status = getVersion(ref info);
        }
        finally
        {
            NativeLibrary.Free(libraryHandle);
        }

        if (status < 0)
        {
            version = null!;
            return false;
        }

        version = new Version(
            checked((int)info.MajorVersion),
            checked((int)info.MinorVersion),
            checked((int)info.BuildNumber));
        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int RtlGetVersionDelegate(ref RtlOsVersionInfo versionInfo);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RtlOsVersionInfo
    {
        public uint Size;
        public uint MajorVersion;
        public uint MinorVersion;
        public uint BuildNumber;
        public uint PlatformId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string ServicePack;
    }
}
