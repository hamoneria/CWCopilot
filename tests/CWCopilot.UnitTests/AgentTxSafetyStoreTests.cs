using CWCopilot.Agent;

namespace CWCopilot.UnitTests;

public sealed class AgentTxSafetyStoreTests
{
    [Fact]
    public void UnconfirmedTransmissionSurvivesRestartUntilReceiveIsConfirmed()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-safety-" + Guid.NewGuid().ToString("N"));
        try
        {
            AgentTxSafetyStore initial = new(directory);
            Assert.False(initial.RequiresRecovery);
            initial.MarkUnconfirmed();
            AgentTxSafetyStore restarted = new(directory);
            Assert.True(restarted.RequiresRecovery);
            restarted.ConfirmReceive();
            Assert.False(new AgentTxSafetyStore(directory).RequiresRecovery);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
