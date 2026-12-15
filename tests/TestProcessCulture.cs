using System.Globalization;
using System.Runtime.CompilerServices;
using Xunit.Abstractions;

namespace CWCopilot.Tests;

public sealed class TestProcessCulture(ITestOutputHelper output)
{
    private const string Variable = "CWCOPILOT_TEST_CULTURE";

    // Только в отдельном testhost с явно заданной матрицей. Локальный запуск наследует язык ОС.
    [ModuleInitializer]
    internal static void SelectCulture()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } name) return;
        CultureInfo culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    [Fact]
    public void TestHostUsesRequestedCulture()
    {
        string culture = CultureInfo.CurrentCulture.Name;
        string ui = CultureInfo.CurrentUICulture.Name;
        output.WriteLine($"CurrentCulture={culture}, CurrentUICulture={ui}");
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } expected) return;
        Assert.Equal(expected, culture);
        Assert.Equal(expected, ui);
    }
}
