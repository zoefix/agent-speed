using AgentSpeed.Presentation.Settings;

namespace AgentSpeed.Presentation.Tests;

public class SystemUsageSettingsTests
{
    [Fact]
    public void SystemUsageIsOffForExistingSettings()
    {
        Assert.False(SettingsSerializer.Deserialize("{\"version\":2,\"taskbar\":{}}").BarSystemUsage);
    }

    [Fact]
    public void SystemUsageToggleSurvivesRestart()
    {
        var settings = SettingsSerializer.Deserialize("{\"version\":2,\"taskbar\":{\"systemUsage\":true}}");
        Assert.True(settings.BarSystemUsage);
        Assert.True(SettingsSerializer.Deserialize(SettingsSerializer.Serialize(settings)).BarSystemUsage);
        Assert.False(SettingsSerializer.Deserialize(SettingsSerializer.Serialize(settings with { BarSystemUsage = false })).BarSystemUsage);
    }
}
