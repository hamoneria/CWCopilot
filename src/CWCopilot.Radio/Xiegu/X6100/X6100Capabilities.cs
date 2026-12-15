using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Xiegu.X6100;

/// <summary>
/// Диапазоны и режимы приёма X6100. Для передачи CW используется отдельный
/// USB-аудиотракт с управлением PTT через CAT.
/// </summary>
public static class X6100Capabilities
{
    public const long GeneralCoverageStartHz = 500_000;
    public const long GeneralCoverageEndHz = 30_000_000;
    public const long SixMetreStartHz = 50_000_000;
    public const long SixMetreEndHz = 54_000_000;

    public static bool SupportsReceiveFrequency(RadioFrequency frequency) =>
        frequency.Hertz is >= GeneralCoverageStartHz and <= GeneralCoverageEndHz or
            >= SixMetreStartHz and <= SixMetreEndHz;

    public static bool SupportsMode(RadioMode mode) => mode is
        RadioMode.Lsb or
        RadioMode.Usb or
        RadioMode.Am or
        RadioMode.Cw or
        RadioMode.Fm or
        RadioMode.CwReverse;

    public static void EnsureReceiveFrequencySupported(RadioFrequency frequency)
    {
        if (!SupportsReceiveFrequency(frequency))
        {
            throw new ArgumentOutOfRangeException(
                nameof(frequency),
                "X6100 receive frequency must be within 0.5–30 MHz or 50–54 MHz.");
        }
    }

    public static void EnsureModeSupported(RadioMode mode)
    {
        if (!SupportsMode(mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode),
                "The documented X6100 CAT subset does not support this mode.");
        }
    }
}
