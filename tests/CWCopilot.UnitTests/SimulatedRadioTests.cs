using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Simulation;

namespace CWCopilot.UnitTests;

public sealed class SimulatedRadioTests
{
    [Fact]
    public async Task GetStateRequiresConnection()
    {
        await using SimulatedRadio radio = new();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await radio.GetStateAsync());
    }

    [Fact]
    public async Task SetFrequencyAndModeUpdatesReceiveStateWithoutTx()
    {
        await using SimulatedRadio radio = new();
        await radio.ConnectAsync();

        await radio.SetFrequencyAsync(new RadioFrequency(7_030_000));
        await radio.SetModeAsync(RadioMode.CwReverse);

        RadioState state = await radio.GetStateAsync();
        Assert.Equal(7_030_000, state.Frequency.Hertz);
        Assert.Equal(RadioMode.CwReverse, state.Mode);
        Assert.False(state.IsTransmitting);
    }

    [Fact]
    public async Task DisposeCanBeCalledMoreThanOnce()
    {
        SimulatedRadio radio = new();
        await radio.ConnectAsync();

        await radio.DisposeAsync();
        await radio.DisposeAsync();
    }
}
