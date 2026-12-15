using System.Windows;
using CWCopilot.Desktop;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class DesktopWindowPlacementTests
{
    [Fact]
    public void ClampKeepsWindowInsideCurrentWorkArea()
    {
        Rect workArea = new(100, 50, 700, 453);
        DesktopWindowPlacement placement = DesktopWindowPlacementPolicy.Clamp(
            new DesktopWindowPlacement(
                Left: -4000,
                Top: 3000,
                Width: 2000,
                Height: 1200,
                Maximized: false),
            workArea,
            minimumWidth: 680,
            minimumHeight: 430,
            defaultWidth: 700,
            defaultHeight: 453);

        Assert.Equal(workArea.Left, placement.Left);
        Assert.Equal(workArea.Top, placement.Top);
        Assert.Equal(workArea.Width, placement.Width);
        Assert.Equal(workArea.Height, placement.Height);
        Assert.True(workArea.Contains(
            new Rect(
                placement.Left,
                placement.Top,
                placement.Width,
                placement.Height)));
    }

    [Fact]
    public void ClampUsesSafeDefaultsForInvalidGeometry()
    {
        Rect workArea = new(0, 0, 840, 544);

        DesktopWindowPlacement placement = DesktopWindowPlacementPolicy.Clamp(
            new DesktopWindowPlacement(
                double.NaN,
                double.PositiveInfinity,
                -1,
                0,
                Maximized: true),
            workArea,
            minimumWidth: 680,
            minimumHeight: 430,
            defaultWidth: 800,
            defaultHeight: 500);

        Assert.Equal(800, placement.Width);
        Assert.Equal(500, placement.Height);
        Assert.Equal(20, placement.Left);
        Assert.Equal(22, placement.Top);
        Assert.True(placement.Maximized);
    }

    [Fact]
    public void TwoDesktopInstancesPersistIndependentPlacements()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-window-placement-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            DesktopInstanceContext.Configure(["--instance", "station-a"]);
            string firstPath = Path.Combine(
                DesktopInstanceContext.ResolveDataPaths(directory).UserSettingsDirectory,
                "window-placement.json");
            DesktopWindowPlacementStore firstStore = new(firstPath);
            DesktopWindowPlacement first = new(10, 20, 700, 453, false);
            Assert.True(firstStore.TrySave(first));

            DesktopInstanceContext.Configure(["--instance", "station-b"]);
            string secondPath = Path.Combine(
                DesktopInstanceContext.ResolveDataPaths(directory).UserSettingsDirectory,
                "window-placement.json");
            DesktopWindowPlacementStore secondStore = new(secondPath);
            DesktopWindowPlacement second = new(100, 120, 840, 544, true);
            Assert.True(secondStore.TrySave(second));

            Assert.NotEqual(firstPath, secondPath);
            Assert.Equal(first, firstStore.Load());
            Assert.Equal(second, secondStore.Load());
        }
        finally
        {
            DesktopInstanceContext.Configure([]);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void CorruptPlacementDoesNotBlockDesktopStartup()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-window-placement-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(directory, "window-placement.json");
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, "{not-json");

            Assert.Null(new DesktopWindowPlacementStore(path).Load());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
