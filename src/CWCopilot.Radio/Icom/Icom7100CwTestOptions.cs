using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Icom;

public sealed record Icom7100CwTestOptions
{
    public const int DefaultLowRfPowerLevel = 13;

    public Icom7100CwTestOptions(
        RadioFrequency frequency,
        int rfPowerLevel = DefaultLowRfPowerLevel)
    {
        if (rfPowerLevel is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rfPowerLevel),
                rfPowerLevel,
                "RF power level must be between 0 and 255.");
        }

        Frequency = frequency;
        RfPowerLevel = rfPowerLevel;
    }

    public RadioFrequency Frequency { get; }

    public int RfPowerLevel { get; }
}
