using System.Text.Json;
using SleekHub.Core.Data;
using SleekHub.Core.Games;

namespace SleekHub.Core.Tests;

/// <summary>What earlier versions saved must be read, and what is saved now must be the same text.</summary>
public class JsonTests
{
    [Fact]
    public void Prepared_settings_are_the_same_text_both_ways()
    {
        var s = new AppSettings { Theme = AppTheme.Light, SearchHotkey = "Ctrl+Alt+Ü", UpdateNightDays = [DayOfWeek.Monday, DayOfWeek.Friday], UpdateNightLast = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local), PowerSchemeToRestore = Guid.NewGuid(), SleekHostPacks = new() { [@"C:\packs\a"] = "1.0.1" }, DashboardMetrics = ["Cpu"] };
        foreach (var x in new[] { new AppSettings(), s })
        {
            var old = JsonSerializer.Serialize(x);
            Assert.Equal(old, JsonSerializer.Serialize(x, Json.Default.AppSettings));
            Assert.Equal(old, JsonSerializer.Serialize(JsonSerializer.Deserialize(old, Json.Default.AppSettings)));
        }
        // Missing values keep their defaults and unknown ones are skipped, as when changing between versions.
        var part = JsonSerializer.Deserialize("""{"StartMinimized":true,"Gone":{"a":[1]},"PrismPath":null}""", Json.Default.AppSettings)!;
        Assert.Equal(JsonSerializer.Serialize(new AppSettings { StartMinimized = true }), JsonSerializer.Serialize(part));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Theme":"x"}""", Json.Default.AppSettings));
    }

    [Fact]
    public void Prepared_launches_are_the_same_text_both_ways()
    {
        foreach (var l in new LaunchSpec[] { new(LaunchKind.Uri, "steam://run/1"), new(LaunchKind.Executable, @"C:\a & b\ä.exe", ["-w", "a b"], @"C:\a") })
        {
            var old = JsonSerializer.Serialize(l);
            Assert.Equal(old, JsonSerializer.Serialize(l, Json.Default.LaunchSpec));
            Assert.Equal(old, JsonSerializer.Serialize(JsonSerializer.Deserialize(old, Json.Default.LaunchSpec)));
        }
        Assert.Equal(new LaunchSpec(LaunchKind.Uri, "x"), JsonSerializer.Deserialize("""{"Kind":1,"Target":"x"}""", Json.Default.LaunchSpec));
    }
}
