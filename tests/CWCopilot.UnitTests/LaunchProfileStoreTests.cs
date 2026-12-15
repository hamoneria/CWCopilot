using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class LaunchProfileStoreTests
{
    [Fact]
    public void ProfilesSurviveRestartAndRejectStaleSave()
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            LaunchProfileStore store = new(root); LaunchProfileCatalog initial = store.Load();
            LaunchProfile profile = new() { Name = "Учебная станция", Training = true, HostsTrainingRoom = true };
            store.Save(initial with { SelectedId = profile.Id, Profiles = [profile] });
            LaunchProfileCatalog loaded = new LaunchProfileStore(root).Load();
            Assert.Equal(profile, Assert.Single(loaded.Profiles));
            Assert.Equal(profile.Id, loaded.SelectedId);
            Assert.Throws<InvalidOperationException>(() => store.Save(initial));
            Assert.Throws<InvalidDataException>(() => LaunchProfileStore.Validate(profile with { Id = "../other" }));
        }
        finally { Directory.Delete(root, true); }
    }
}
