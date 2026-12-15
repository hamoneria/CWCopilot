using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class UiLocalizerBindingTests
{
    [Fact]
    public void ApplyingLocalizationPreservesTemplateContentAndLiveTooltipBindings()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                TextBlock source = new() { Text = UiText.Get("StartReceive") };
                Button button = new() { Content = source.Text };
                button.Template = (ControlTemplate)XamlReader.Parse("""
                    <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
                      <TextBlock x:Name="Caption" Text="{TemplateBinding Content}" />
                    </ControlTemplate>
                    """);
                button.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = source });
                TextBlock boundText = new();
                boundText.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source });
                TextBlock staticText = new() { Text = "StartReceive" };
                StackPanel root = new();
                root.Children.Add(button);
                root.Children.Add(boundText);
                root.Children.Add(staticText);
                root.Measure(new Size(400, 200));
                root.Arrange(new Rect(0, 0, 400, 200));
                button.ApplyTemplate();
                TextBlock caption = (TextBlock)button.Template.FindName("Caption", button);
                Assert.Equal(source.Text, caption.Text);

                UiLocalizer.Apply(root);
                UiLocalizer.Apply(root);
                Assert.Equal(UiText.Get("StartReceive"), staticText.Text);
                Assert.True(BindingOperations.IsDataBound(button, FrameworkElement.ToolTipProperty));
                Assert.True(BindingOperations.IsDataBound(boundText, TextBlock.TextProperty));
                button.Content = UiText.Get("ApplyAndContinueReceive");
                source.Text = UiText.Get("StationConnected");
                root.UpdateLayout();
                Assert.Equal(UiText.Get("ApplyAndContinueReceive"), caption.Text);
                Assert.Equal(source.Text, button.ToolTip);
                Assert.Equal(source.Text, boundText.Text);
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        if (failure is not null) throw failure;
    }
}
