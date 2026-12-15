using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace CWCopilot.Storage.Updates;

public sealed record ProductBuildIdentity(string Version, string Sha256);

public static class ProductBuild
{
    private static readonly Lazy<ProductBuildIdentity> Identity = new(ReadIdentity);
    public static ProductBuildIdentity Current => Identity.Value;
    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "Пустой Location намеренно используется только для определения единой сборки; путь из него не строится.")]
    public static bool IsSingleFile() => typeof(ProductBuild).Assembly.Location.Length == 0;
    private static ProductBuildIdentity ReadIdentity()
    {
        string? executable = Environment.ProcessPath;
        string assembly = Path.Combine(AppContext.BaseDirectory, "CWCopilot.Storage.dll");
        string path = !IsSingleFile() && File.Exists(assembly) ? assembly
            : executable ?? throw new InvalidOperationException("Не определена установленная программа.");
        string version = FileVersionInfo.GetVersionInfo(path).ProductVersion
            ?? typeof(ProductBuild).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        return new(version, SignedUpdatePackage.HashFile(path));
    }
}
