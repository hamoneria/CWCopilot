using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CWCopilot.Desktop;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class LaunchProfileWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServerDefaultsAreExplicitAndUnavailableRestrictionIsPreserved(bool savedRestriction)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            string root = Path.Combine(Path.GetTempPath(), "cwcopilot-launch-ui-" + Guid.NewGuid().ToString("N"));
            try
            {
                LaunchProfileStore store = new(root);
                if (savedRestriction)
                {
                    LaunchProfile profile = new()
                    {
                        Name = "Test station",
                        Role = LaunchRole.Server,
                        AllowNetwork = true,
                        AccessMode = LaunchAccessMode.Password,
                        NetworkAddress = "192.0.2.50"
                    };
                    store.Save(store.Load() with { Profiles = [profile], SelectedId = profile.Id });
                }
                Type type = typeof(MainWindow).Assembly.GetType("CWCopilot.Desktop.LaunchProfilesWindow", true)!;
                Window window = (Window)Activator.CreateInstance(type, store)!;
                T Field<T>(string name) => (T)type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                if (!savedRestriction)
                {
                    Assert.Equal(Visibility.Visible, Field<TextBlock>("_firstProfile").Visibility);
                    Assert.Equal(Visibility.Collapsed, Field<Button>("_newProfile").Visibility);
                    Assert.Equal(Visibility.Collapsed, Field<ListBox>("_profiles").Visibility);
                    Field<ComboBox>("_role").SelectedIndex = (int)LaunchRole.Server;
                    Assert.Equal(0, Field<ComboBox>("_access").SelectedIndex);
                    Assert.Equal("7310", Field<TextBox>("_port").Text);
                    Assert.Contains("7310", Field<TextBlock>("_networkHint").Text, StringComparison.Ordinal);
                    Field<TextBox>("_port").Text = "17310";
                    Assert.Contains("17310", Field<TextBlock>("_networkHint").Text, StringComparison.Ordinal);
                    Field<RadioButton>("_network").IsChecked = true;
                    Assert.False(Field<RadioButton>("_tunnel").IsChecked);
                    Field<RadioButton>("_tunnel").IsChecked = true;
                    Field<ComboBox>("_role").SelectedIndex = (int)LaunchRole.Client;
                    Assert.Equal(Visibility.Collapsed, Field<RadioButton>("_tunnel").Visibility);
                    Field<ComboBox>("_role").SelectedIndex = (int)LaunchRole.Server;
                }
                else Assert.Equal(Visibility.Visible, Field<Button>("_newProfile").Visibility);
                Assert.Equal(savedRestriction, Field<RadioButton>("_network").IsChecked);
                Assert.Equal(!savedRestriction, Field<RadioButton>("_tunnel").IsChecked);
                Assert.Equal(savedRestriction ? "192.0.2.50" : "", Field<ComboBox>("_networkAddress").SelectedValue);
                Assert.Equal(savedRestriction, Field<Expander>("_networkAdvanced").IsExpanded);
                Assert.False(string.IsNullOrWhiteSpace(Field<TextBlock>("_networkHint").Text));
                window.Close();
            }
            catch (Exception exception) { failure = exception; }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }
}
