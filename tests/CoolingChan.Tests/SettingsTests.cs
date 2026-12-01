using CoolingChan.Core;
using CoolingChan.Hardware;
using Xunit;

namespace CoolingChan.Tests;

[Collection(SharedStateCollection.Name)]
public class SettingsTests
{
    [Fact]
    public void Settings_are_saved_and_loaded_back()
    {
        string dir = Path.Combine(Path.GetTempPath(), "coolingchan-settings-" + Guid.NewGuid().ToString("N"));
        string old = Settings.Folder;
        Settings.Folder = dir;
        try
        {
            var s = new Settings { PerfMode = PerfMode.Turbo, ManualCpu = 42, StripX = 10 };
            Settings.Save("settings.json", s);
            Assert.True(File.Exists(Path.Combine(dir, "settings.json")), "settings.json was not written");
            var back = Settings.Load<Settings>("settings.json");
            Assert.Equal(PerfMode.Turbo, back.PerfMode);
            Assert.Equal(42, back.ManualCpu);
        }
        finally
        {
            Settings.Folder = old;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

/// <summary>Tests that touch process-wide state (Settings.Folder, sync context) never run in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedStateCollection
{
    public const string Name = "Shared process state";
}
