using SleekHub.Platform;
using Xunit.Abstractions;

namespace SleekHub.Windows.Tests;

public sealed class DriveTests(ITestOutputHelper o)
{
    [Fact]
    public void Windows_lists_its_drives()
    {
        var all = DriveHealth.Read();
        Assert.NotNull(all);
        foreach (var d in all) o.WriteLine($"{d} letters: {string.Join(" ", d.Letters)}");
        Assert.NotEmpty(all);
        Assert.All(all, d => { Assert.NotEqual("", d.Model); Assert.True(d.Bytes > 0); });
        Assert.Contains(all, d => d.Letters.Contains(@"C:\"));
    }
    [Theory]
    [InlineData(4, 17, "NVMe SSD")]
    [InlineData(4, 11, "SSD")]
    [InlineData(3, 11, "Hard disk")]
    [InlineData(0, 7, "USB drive")]
    [InlineData(null, null, "Drive")]
    public void Kinds_have_plain_names(int? media, int? bus, string name) => Assert.Equal(name, DriveHealth.Kind(media, bus));
}
