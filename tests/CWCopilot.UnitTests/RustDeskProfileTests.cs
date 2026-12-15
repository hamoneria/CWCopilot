using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CWCopilot.Agent;
using CWCopilot.Desktop;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class RustDeskProfileTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportsLegacyChoiceWithoutOverridingExplicitNewChoice(bool import)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-rustdesk-profile-" + Guid.NewGuid().ToString("N"));
        try
        {
            LaunchProfile profile = new() { Role = LaunchRole.Client, RustDeskCompatibilityRelay = import ? null : false };
            LaunchProfileStore store = new(Path.Combine(root, "settings"));
            store.Save(store.Load() with { Profiles = [profile], SelectedId = profile.Id });
            string legacy = Path.Combine(root, "clients", profile.Id, "settings");
            Directory.CreateDirectory(legacy);
            await new DesktopConnectionSettingsStore(Path.Combine(legacy, "desktop-connection.json"))
                .SaveAsync(new DesktopConnectionSettings(Mode: DesktopConnectionMode.Remote,
                    RustDeskCompatibilityRelay: true, TrustedNetworkMode: true));
            LaunchProfile restored = Assert.Single(store.Load().Profiles);
            Assert.Equal(import, restored.RustDeskCompatibilityRelay);
            store.Save(store.Load());
            Assert.Equal(import, Assert.Single(store.Load().Profiles).RustDeskCompatibilityRelay);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, AgentAccessRole.Robot)]
    [InlineData(true, AgentAccessRole.Robot)]
    [InlineData(true, AgentAccessRole.Monitor)]
    public void TunnelTrustIsExplicitAndNeverIgnoresAWrongPassword(bool trust, AgentAccessRole role)
    {
        AgentOptions options = new(new Uri("http://127.0.0.1:7310"))
        {
            PasswordlessOnLoopback = trust,
            PasswordlessRole = role,
            AccessToken = "synthetic-local-token-00000000000000000000000"
        };
        foreach (string value in new[] { "127.0.0.1", "::1", "::ffff:127.0.0.1" })
        {
            IPAddress address = IPAddress.Parse(value);
            Assert.Equal(trust ? role : (AgentAccessRole?)null, AgentAccessAuthenticator.Authenticate(options, null, address));
            Assert.Null(AgentAccessAuthenticator.Authenticate(options, "wrong-password", address));
        }
        Assert.Null(AgentAccessAuthenticator.Authenticate(options, null, IPAddress.Parse("192.0.2.20")));
    }

    [Fact]
    public void InvalidAddressStaysInProfileEditorInsteadOfCrashing()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            string root = Path.Combine(Path.GetTempPath(), "cwcopilot-invalid-origin-" + Guid.NewGuid().ToString("N"));
            Window? window = null;
            try
            {
                LaunchProfileStore store = new(Path.Combine(root, "settings"));
                LaunchProfile profile = new() { Role = LaunchRole.Client };
                store.Save(store.Load() with { Profiles = [profile], SelectedId = profile.Id });
                new DesktopConnectionSettingsStore(Path.Combine(root, "clients", profile.Id, "settings", "desktop-connection.json"))
                    .SaveAsync(new DesktopConnectionSettings(Mode: DesktopConnectionMode.Remote,
                        RustDeskCompatibilityRelay: true, TrustedNetworkMode: true)).GetAwaiter().GetResult();
                Type type = typeof(MainWindow).Assembly.GetType("CWCopilot.Desktop.LaunchProfilesWindow", true)!;
                window = (Window)Activator.CreateInstance(type, store)!;
                object Field(string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                Assert.True(((CheckBox)Field("_rustDesk")).IsChecked);
                Assert.Equal(System.Windows.Media.Colors.White,
                    ((System.Windows.Media.SolidColorBrush)((CheckBox)Field("_rustDesk")).Foreground).Color);
                ((TextBox)Field("_server")).Text = "http://localhost:7310/api/v1/health";
                type.GetMethod("SaveAndOpen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                Assert.False(string.IsNullOrWhiteSpace(((TextBlock)Field("_status")).Text));
                Assert.Equal(profile.ServerUrl, Assert.Single(store.Load().Profiles).ServerUrl);
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }
}
