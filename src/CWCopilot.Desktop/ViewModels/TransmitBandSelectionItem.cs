using System.ComponentModel;
using System.Runtime.CompilerServices;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Desktop.ViewModels;

public sealed class TransmitBandSelectionItem(string name) : INotifyPropertyChanged
{
    private bool _isSelected;
    private int _maximumRfPowerLevel = TransmitPowerLimitPolicy.DefaultMaximumRfPowerLevel;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPowerLimitEnabled)));
        }
    }

    public bool IsPowerLimitEnabled => IsSelected;

    public double MaximumPowerPercent
    {
        get => _maximumRfPowerLevel * 100d /
            TransmitPowerLimitPolicy.FullScaleRfPowerLevel;
        set
        {
            int level = (int)Math.Round(
                Math.Clamp(value, 0, 100) *
                TransmitPowerLimitPolicy.FullScaleRfPowerLevel / 100d,
                MidpointRounding.AwayFromZero);
            SetMaximumRfPowerLevel(level);
        }
    }

    public int MaximumRfPowerLevel => _maximumRfPowerLevel;

    public string MaximumPowerDisplay =>
        $"{Math.Round(MaximumPowerPercent):0}% ({MaximumRfPowerLevel}/255)";

    public void SetMaximumRfPowerLevel(int level)
    {
        if (level is < 0 or > TransmitPowerLimitPolicy.FullScaleRfPowerLevel)
        {
            throw new ArgumentOutOfRangeException(nameof(level));
        }

        if (_maximumRfPowerLevel == level)
        {
            return;
        }

        _maximumRfPowerLevel = level;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MaximumRfPowerLevel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MaximumPowerPercent)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MaximumPowerDisplay)));
    }
}
