using CWCopilot.Application.Transmission;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;
using CWCopilot.Radio.Simulation;

namespace CWCopilot.UnitTests;

public sealed class ManualCwTransmissionServiceTests
{
    [Fact]
    public async Task SendsConfirmedPlanOnlyToSimulator()
    {
        await using SimulatedCwKeyer keyer = new();
        ManualCwTransmissionService service = new(keyer);

        MorseKeyingPlan plan = await service.SendAsync(
            "CQ XX0TEST",
            20,
            operatorConfirmed: true);

        Assert.Single(keyer.SentPlans);
        Assert.Same(plan, keyer.SentPlans[0]);
    }

    [Fact]
    public async Task RejectsMissingOperatorConfirmation()
    {
        await using SimulatedCwKeyer keyer = new();
        ManualCwTransmissionService service = new(keyer);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendAsync("TEST", 20, operatorConfirmed: false));
        Assert.Empty(keyer.SentPlans);
    }

    [Fact]
    public async Task RejectsHardwareKeyerUntilSafetyPolicyExists()
    {
        await using HardwareKeyerStub keyer = new();
        ManualCwTransmissionService service = new(keyer);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendAsync("TEST", 20, operatorConfirmed: true));
        Assert.False(keyer.WasCalled);
    }

    private sealed class HardwareKeyerStub : ICwKeyer
    {
        public string DisplayName => "Synthetic hardware stub";

        public bool IsHardware => true;

        public bool WasCalled { get; private set; }

        public Task SendAsync(
            MorseKeyingPlan plan,
            CancellationToken cancellationToken = default)
        {
            WasCalled = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
