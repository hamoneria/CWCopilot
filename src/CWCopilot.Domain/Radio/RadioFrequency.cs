using System.Globalization;

namespace CWCopilot.Domain.Radio;

public readonly record struct RadioFrequency : IComparable<RadioFrequency>
{
    public const long MinimumHertz = 1;
    public const long MaximumHertz = 10_000_000_000;

    public RadioFrequency(long hertz)
    {
        if (hertz is < MinimumHertz or > MaximumHertz)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hertz),
                hertz,
                $"Frequency must be between {MinimumHertz} and {MaximumHertz} Hz.");
        }

        Hertz = hertz;
    }

    public long Hertz { get; }

    public decimal Megahertz => Hertz / 1_000_000m;

    public static RadioFrequency FromMegahertz(decimal megahertz)
    {
        long hertz = checked(decimal.ToInt64(megahertz * 1_000_000m));
        return new RadioFrequency(hertz);
    }

    public int CompareTo(RadioFrequency other) => Hertz.CompareTo(other.Hertz);

    public static bool operator <(RadioFrequency left, RadioFrequency right) =>
        left.Hertz < right.Hertz;

    public static bool operator <=(RadioFrequency left, RadioFrequency right) =>
        left.Hertz <= right.Hertz;

    public static bool operator >(RadioFrequency left, RadioFrequency right) =>
        left.Hertz > right.Hertz;

    public static bool operator >=(RadioFrequency left, RadioFrequency right) =>
        left.Hertz >= right.Hertz;

    public override string ToString() =>
        $"{Megahertz.ToString("0.000000", CultureInfo.InvariantCulture)} MHz";
}
