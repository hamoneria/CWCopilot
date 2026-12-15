using CWCopilot.Radio.Discovery;

namespace CWCopilot.UnitTests;

public sealed class SerialPortDeviceTests
{
    [Fact]
    public void ConstructorRejectsBlankPortName()
    {
        Assert.Throws<ArgumentException>(() => new SerialPortDevice("   "));
    }

    [Fact]
    public void ConstructorTrimsPortName()
    {
        SerialPortDevice device = new("  TESTPORT-A  ");

        Assert.Equal("TESTPORT-A", device.PortName);
    }
}

