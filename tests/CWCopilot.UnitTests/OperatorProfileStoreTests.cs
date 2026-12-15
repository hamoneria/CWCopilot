using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class OperatorProfileStoreTests
{
    [Fact]
    public async Task SavesAndLoadsSyntheticProfileAtomically()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-profile-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "operator.json");
        OperatorProfileStore store = new(path);
        OperatorProfile expected = new(
            "xx0test",
            "Testop",
            "Testville",
            "AA00AA",
            "Testland",
            "Sample City");

        try
        {
            Assert.Null(await store.LoadAsync());

            await store.SaveAsync(expected);
            OperatorProfile actual = Assert.IsType<OperatorProfile>(await store.LoadAsync());

            Assert.Equal(expected, actual);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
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
