using CWCopilot.Agent;

namespace CWCopilot.UnitTests;

public sealed class StopAuditSourceTests
{
    [Theory]
    [InlineData("desktop-a1b2c3")]
    [InlineData("cli-ABC123")]
    [InlineData("viewer_01.local")]
    public void PreservesBoundedMetadataOnlyClientId(string value) =>
        Assert.Equal(value, StopAuditSource.Normalize(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("client with spaces")]
    [InlineData("client\r\nforged-log-entry")]
    public void ReplacesMissingOrUnsafeClientId(string? value) =>
        Assert.Equal(StopAuditSource.Unidentified, StopAuditSource.Normalize(value));
}
