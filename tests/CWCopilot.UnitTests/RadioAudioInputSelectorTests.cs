using CWCopilot.Audio.Discovery;

namespace CWCopilot.UnitTests;

public sealed class RadioAudioInputSelectorTests
{
    [Fact]
    public void MissingSavedDeviceDoesNotSelectAnotherMicrophoneByIndexOrHeuristic()
    {
        AudioDeviceInfo system = Input("synthetic-system", "Synthetic Microphone");
        AudioDeviceInfo otherRadio = Input("synthetic-other", "Other USB Audio CODEC");
        Assert.Null(RadioAudioInputSelector.Select([system, otherRadio], "synthetic-missing", null, 1));
        Assert.Null(RadioAudioInputSelector.Select([system, otherRadio], "synthetic-missing", "Saved radio", 1));
    }

    [Fact]
    public void ChangedDeviceIdAllowsOnlyAnUnambiguousSavedDisplayName()
    {
        AudioDeviceInfo first = Input("synthetic-new", "Synthetic saved audio");
        AudioDeviceInfo second = Input("synthetic-another", "Synthetic saved audio");
        Assert.Equal(first, RadioAudioInputSelector.Select([first], "synthetic-old", first.DisplayName, 1));
        Assert.Null(RadioAudioInputSelector.Select([first, second], "synthetic-old", first.DisplayName, 1));
        Assert.Equal(second, RadioAudioInputSelector.Select([first, second], second.Id, second.DisplayName, 1));
    }

    [Fact]
    public void SelectsSingleKnownRadioInputWithoutChoosingSystemMicrophone()
    {
        AudioDeviceInfo system = Input("synthetic-system", "Synthetic Microphone Array");
        AudioDeviceInfo radio = Input("synthetic-radio", "Microphone (USB Audio CODEC)");

        AudioDeviceInfo? selected = RadioAudioInputSelector.Select([system, radio]);

        Assert.Equal(radio, selected);
    }

    [Fact]
    public void RefusesAmbiguousKnownRadioInputs()
    {
        AudioDeviceInfo first = Input("synthetic-radio-1", "Microphone (USB Audio CODEC)");
        AudioDeviceInfo second = Input("synthetic-radio-2", "Line (USB Audio CODEC)");

        AudioDeviceInfo? selected = RadioAudioInputSelector.Select([first, second]);

        Assert.Null(selected);
    }

    private static AudioDeviceInfo Input(string id, string name) =>
        new(id, name, AudioDeviceFlow.Input, isDefault: false);
}
