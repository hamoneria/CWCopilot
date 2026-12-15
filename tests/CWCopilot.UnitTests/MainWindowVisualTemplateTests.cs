using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class MainWindowVisualTemplateTests
{
    private static readonly string[] PrimaryHeaderButtonNames =
    [
        "TakeControlButton",
        "ReleaseControlButton",
        "EmergencyStopButton"
    ];

    // У каждого окна свой STA-поток. Язык соседних тестов и системные настройки не меняем.
    private static void SetWindowThreadLanguage(string language)
    {
        UiText.UseCurrentCultureForTests();
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
    }

    [Fact]
    public void CopyableOperatorLogTemplatesMaterializeOnStaThread()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            MainWindow? window = null;
            try
            {
                SetWindowThreadLanguage("ru-RU");
                window = new MainWindow();
                ListBox timeline = Assert.IsType<ListBox>(window.FindName("TimelineList"));
                ListBox traffic = Assert.IsType<ListBox>(window.FindName("TrafficList"));
                Button stationProfiles = Assert.IsType<Button>(
                    window.FindName("StationProfilesButton"));
                Assert.Equal("Станция", stationProfiles.Content);
                Button connectionProfiles = Assert.IsType<Button>(
                    window.FindName("ConnectionProfilesButton"));
                Assert.Equal("Подключение", connectionProfiles.Content);
                Assert.Null(window.FindName("SimulationButton"));
                Assert.IsType<AudioSpectrumWaterfallControl>(
                    window.FindName("AudioSpectrumWaterfall"));
                ComboBox runMode = Assert.IsType<ComboBox>(
                    window.FindName("RunModeComboBox"));
                BindingExpression runModeEnabled = Assert.IsType<BindingExpression>(
                    BindingOperations.GetBindingExpression(
                        runMode,
                        UIElement.IsEnabledProperty));
                Assert.Equal(
                    nameof(MainWindowViewModel.CanChangeRunMode),
                    runModeEnabled.ParentBinding.Path.Path);
                ContextMenu trafficMenu = Assert.IsType<ContextMenu>(traffic.ContextMenu);
                Assert.Equal(3, trafficMenu.Items.Count);
                Assert.Equal(
                    "Копировать текст",
                    Assert.IsType<MenuItem>(trafficMenu.Items[0]).Header);
                Assert.Equal(
                    "Подготовить ответ / начать QSO",
                    Assert.IsType<MenuItem>(trafficMenu.Items[2]).Header);
                timeline.ItemsSource = null;
                timeline.Items.Add("Synthetic operator event.");
                traffic.ItemsSource = null;
                traffic.Items.Add(
                    new OperatorTrafficItem(
                        DateTimeOffset.UnixEpoch,
                        OperatorTrafficDirection.Received,
                        "CQ CQ DE XX1TEST K",
                        "700 Hz · 12 WPM",
                        12,
                        14_063_000,
                        IsWorkedBefore: true,
                        WorkedBeforeReason:
                            "20 m · last QSO 7/25/2026 6:30 PM",
                        WorkedBeforeLabel: "WORKED"));

                ArrangeContent(window, 1280, 820);
                AssertHeaderActionsAreVisibleAndReadable(window);
                AssertPressedButtonPalette(window, "PrimaryButton");
                AssertPressedButtonPalette(window, "SecondaryButton");
                AssertPressedButtonPalette(window, "StopButton");
                MaterializeFirstItemTemplate(timeline);
                FrameworkElement trafficCard = MaterializeFirstItemTemplate(traffic);
                TextBlock reason = FindVisualChildByName<TextBlock>(
                    trafficCard,
                    "WorkedBeforeReasonText");
                BindingExpression reasonBinding = Assert.IsType<BindingExpression>(
                    BindingOperations.GetBindingExpression(
                        reason,
                        TextBlock.TextProperty));
                Assert.Equal(
                    nameof(OperatorTrafficItem.WorkedBeforeReason),
                    reasonBinding.ParentBinding.Path.Path);
                Assert.Contains("20 m", reason.Text, StringComparison.Ordinal);
                Assert.Contains("2026", reason.Text, StringComparison.Ordinal);
                Assert.True(reason.ActualHeight > 0);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                window?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF template test timed out.");
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(1050, 680, "ru")]
    [InlineData(1050, 680, "en")]
    [InlineData(1050, 680, "de")]
    [InlineData(1280, 720, "ru")]
    [InlineData(1280, 720, "en")]
    [InlineData(1280, 720, "de")]
    [InlineData(1024, 576, "ru")]
    [InlineData(1024, 576, "en")]
    [InlineData(1024, 576, "de")]
    [InlineData(850, 480, "ru")]
    [InlineData(850, 480, "en")]
    [InlineData(850, 480, "de")]
    [InlineData(840, 544, "ru")]
    [InlineData(840, 544, "en")]
    [InlineData(840, 544, "de")]
    [InlineData(700, 453, "ru")]
    [InlineData(700, 453, "en")]
    [InlineData(700, 453, "de")]
    public void PrimaryHeaderActionsRemainVisibleAndReadable(
        int width,
        int height,
        string language)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            MainWindow? window = null;
            try
            {
                DesktopInstanceContext.Configure([]);
                SetWindowThreadLanguage(language);
                window = new MainWindow
                {
                    Width = width,
                    Height = height
                };
                ArrangeContent(window, width, height);

                AssertHeaderActionsAreVisibleAndReadable(window);
                Assert.Null(window.FindName("SimulationButton"));
                foreach (string name in PrimaryHeaderButtonNames)
                {
                    Button button = Assert.IsType<Button>(window.FindName(name));
                    Assert.False(string.IsNullOrWhiteSpace(button.Content?.ToString()));
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                window?.Dispose();
                DesktopInstanceContext.Configure([]);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF header test timed out.");
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(120, 80, 96)]
    [InlineData(120, 80, 120)]
    [InlineData(120, 80, 144)]
    [InlineData(240, 132, 144)]
    [InlineData(320, 180, 192)]
    public void AudioSpectrumWaterfallRendersAtCompactSizesAndDpi(
        int width,
        int height,
        int dpi)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                AudioSpectrumWaterfallControl control = new();
                for (int frameIndex = 0; frameIndex < 12; frameIndex++)
                {
                    double[] spectrum = Enumerable.Range(0, 96)
                        .Select(bin =>
                            -82 +
                            (Math.Exp(-Math.Pow((bin - 42) / 1.4, 2)) *
                             (frameIndex % 3 == 0 ? 64 : 3)) +
                            Math.Sin((frameIndex * 0.3) + bin) * 1.2)
                        .ToArray();
                    control.Frame = new AgentAudioVisualizationFrame(
                        frameIndex % 3 == 0 ? -25 : -54,
                        frameIndex % 3 == 0 ? -9 : -42,
                        300,
                        1_200,
                        spectrum);
                }

                control.Measure(new Size(width, height));
                control.Arrange(new Rect(0, 0, width, height));
                control.UpdateLayout();
                RenderTargetBitmap bitmap = new(
                    Math.Max(1, (int)Math.Ceiling(width * dpi / 96d)),
                    Math.Max(1, (int)Math.Ceiling(height * dpi / 96d)),
                    dpi,
                    dpi,
                    PixelFormats.Pbgra32);
                bitmap.Render(control);

                Assert.Equal(width, control.ActualWidth);
                Assert.Equal(height, control.ActualHeight);
                Assert.True(bitmap.PixelWidth >= width);
                Assert.True(bitmap.PixelHeight >= height);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF audio render test timed out.");
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    public void CompactMainWindowKeepsPrimaryActionsAtSupportedWindowsDpi(int dpi)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            MainWindow? window = null;
            try
            {
                window = new MainWindow
                {
                    Width = 760,
                    Height = 600
                };
                ArrangeContent(window, 760, 600);
                AssertHeaderActionsAreVisibleAndReadable(window);

                RenderTargetBitmap bitmap = new(
                    (int)Math.Ceiling(760 * dpi / 96d),
                    (int)Math.Ceiling(600 * dpi / 96d),
                    dpi,
                    dpi,
                    PixelFormats.Pbgra32);
                bitmap.Render(Assert.IsAssignableFrom<Visual>(window.Content));

                Assert.Equal((int)Math.Ceiling(760 * dpi / 96d), bitmap.PixelWidth);
                Assert.Equal((int)Math.Ceiling(600 * dpi / 96d), bitmap.PixelHeight);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                window?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "WPF DPI render test timed out.");
        Assert.Null(failure);
    }

    private static void ArrangeContent(MainWindow window, int width, int height)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.ConfigureWorkspaceLayout(width, height);
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();
    }

    private static void AssertHeaderActionsAreVisibleAndReadable(MainWindow window)
    {
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        Button takeControl = Assert.IsType<Button>(
            window.FindName("TakeControlButton"));
        Button releaseControl = Assert.IsType<Button>(
            window.FindName("ReleaseControlButton"));
        Button emergencyStop = Assert.IsType<Button>(
            window.FindName("EmergencyStopButton"));
        WrapPanel secondaryNavigation = Assert.IsType<WrapPanel>(
            window.FindName("SecondaryNavigationPanel"));

        foreach (FrameworkElement element in new FrameworkElement[]
                 {
                     takeControl,
                     releaseControl,
                     emergencyStop,
                     secondaryNavigation
                 })
        {
            Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0, $"{element.Name} was not rendered.");
            Rect bounds = element.TransformToAncestor(root)
                .TransformBounds(new Rect(element.RenderSize));
            Assert.True(bounds.Left >= 0, $"{element.Name} is clipped on the left.");
            Assert.True(
                bounds.Right <= root.ActualWidth + 0.5,
                $"{element.Name} is clipped on the right.");
            Assert.True(bounds.Top >= 0, $"{element.Name} is clipped at the top.");
            Assert.True(
                bounds.Bottom <= 108.5,
                $"{element.Name} extends outside the header.");
        }

        Rect takeBounds = Bounds(takeControl, root);
        Rect releaseBounds = Bounds(releaseControl, root);
        Rect stopBounds = Bounds(emergencyStop, root);
        AssertNoPositiveAreaOverlap(takeBounds, releaseBounds, "Take control", "Release");
        AssertNoPositiveAreaOverlap(releaseBounds, stopBounds, "Release", "STOP");

        foreach (Button button in new[] { takeControl, releaseControl, emergencyStop })
        {
            button.Command = null;
            button.IsEnabled = true;
            button.ApplyTemplate();
            AssertButtonContrast(button);
            button.IsEnabled = false;
            button.ApplyTemplate();
            AssertButtonContrast(button);
        }
    }

    private static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(element.RenderSize));

    private static void AssertNoPositiveAreaOverlap(
        Rect first,
        Rect second,
        string firstName,
        string secondName)
    {
        Rect intersection = Rect.Intersect(first, second);
        Assert.True(
            intersection.IsEmpty || intersection.Width <= 0.5 || intersection.Height <= 0.5,
            $"{firstName} {first} overlaps {secondName} {second}.");
    }

    private static void AssertButtonContrast(Button button)
    {
        Color background = Assert.IsType<SolidColorBrush>(button.Background).Color;
        Color foreground = Assert.IsType<SolidColorBrush>(button.Foreground).Color;
        double contrast = (Math.Max(Luminance(background), Luminance(foreground)) + 0.05) /
            (Math.Min(Luminance(background), Luminance(foreground)) + 0.05);
        Assert.True(
            contrast >= 3,
            $"{button.Name} contrast is only {contrast:F2}:1.");
    }

    private static void AssertPressedButtonPalette(
        MainWindow window,
        string styleKey)
    {
        Style style = Assert.IsType<Style>(window.Resources[styleKey]);
        Trigger pressed = Assert.Single(
            style.Triggers.OfType<Trigger>(),
            trigger =>
                trigger.Property == Button.IsPressedProperty &&
                Equals(trigger.Value, true));
        Color background = Assert.IsType<SolidColorBrush>(
            Assert.Single(
                pressed.Setters.OfType<Setter>(),
                setter => setter.Property == Control.BackgroundProperty)
                .Value).Color;
        Color foreground = Assert.IsType<SolidColorBrush>(
            Assert.Single(
                pressed.Setters.OfType<Setter>(),
                setter => setter.Property == Control.ForegroundProperty)
                .Value).Color;
        double contrast = (Math.Max(Luminance(background), Luminance(foreground)) + 0.05) /
            (Math.Min(Luminance(background), Luminance(foreground)) + 0.05);
        Assert.True(
            contrast >= 3,
            $"{styleKey} pressed contrast is only {contrast:F2}:1.");
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double normalized = value / 255d;
            return normalized <= 0.04045
                ? normalized / 12.92
                : Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) +
            (0.7152 * Channel(color.G)) +
            (0.0722 * Channel(color.B));
    }

    private static FrameworkElement MaterializeFirstItemTemplate(ListBox listBox)
    {
        DataTemplate template = Assert.IsType<DataTemplate>(listBox.ItemTemplate);
        FrameworkElement root = Assert.IsAssignableFrom<FrameworkElement>(template.LoadContent());
        root.DataContext = listBox.Items[0];
        root.ApplyTemplate();
        root.Measure(new Size(500, 200));
        root.Arrange(new Rect(0, 0, 500, 200));
        root.UpdateLayout();
        return root;
    }

    private static T FindVisualChildByName<T>(
        DependencyObject parent,
        string name)
        where T : FrameworkElement
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T typed && typed.Name == name)
            {
                return typed;
            }

            T? nested = TryFindVisualChildByName<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"Visual child '{name}' was not materialized.");
    }

    private static T? TryFindVisualChildByName<T>(
        DependencyObject parent,
        string name)
        where T : FrameworkElement
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T typed && typed.Name == name)
            {
                return typed;
            }

            T? nested = TryFindVisualChildByName<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
