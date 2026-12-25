using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SleekHub.Core.Tests;

public sealed class SelfUpdateTests : IDisposable
{
    private readonly Sandbox _b = new();
    private readonly FakeWeb _web = new();
    public void Dispose() => _b.Dispose();

    private static readonly Version Now = new(0, 18, 0);
    private const string Url = "https://github.com/ovprlord/SleekHub/releases/download/v0.19.0/SleekHub.zip";
    private static byte[] Zip(string name, string text)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
        return ms.ToArray();
    }
    private static string Json(string tag, byte[] zip, string url = Url, string? sum = null, string? page = null) =>
        $$"""{"tag_name":"{{tag}}","name":"SleekHub","html_url":"{{page ?? $"https://github.com/ovprlord/SleekHub/releases/tag/{tag}"}}","assets":[{"name":"sleek-host.jar","browser_download_url":"x"},{"name":"SleekHub.zip","size":{{zip.Length}},"digest":"sha256:{{sum ?? Convert.ToHexStringLower(SHA256.HashData(zip))}}","browser_download_url":"{{url}}"}]}""";
    private SelfUpdate Up() => new(new HttpClient(_web));

    [Fact]
    public async Task A_new_version_is_found_checked_and_put_in_place()
    {
        var exe = _b.File("old", "app", "My Hub.exe");
        var zip = Zip("SleekHub.exe", "new");
        _web.Json("releases/latest", Json("v0.19.0", zip)).File(Url, zip);
        var r = await Up().CheckAsync(Now, default);
        Assert.Equal(new Version(0, 19, 0), r!.Version);
        Assert.StartsWith("https://github.com/ovprlord/SleekHub/", r.PageUrl);
        var fresh = await Up().FetchAsync(r, exe, null, default);
        Assert.Equal("old", File.ReadAllText(exe));
        SelfUpdate.Swap(exe, fresh);
        Assert.Equal("new", File.ReadAllText(exe));
        Assert.Equal("old", File.ReadAllText(SelfUpdate.Before(exe)));
        _b.File("half", "app", "My Hub.exe.0123abcd.zip");
        var other = _b.File("mine", "app", "My Hub.exe.holidays.zip");
        SelfUpdate.Tidy(exe);
        Assert.Equal([exe, other], Directory.GetFiles(Path.GetDirectoryName(exe)!).Order());
    }

    [Theory]
    [InlineData("v0.18.0")]
    [InlineData("v0.18")]
    [InlineData("v0.17.9")]
    public async Task The_same_or_an_older_version_is_not_offered(string tag)
    {
        _web.Json("releases/latest", Json(tag, []));
        Assert.Null(await Up().CheckAsync(Now, default));
    }

    [Fact]
    public async Task Files_from_elsewhere_or_without_a_checksum_are_never_installed()
    {
        _web.Json("releases/latest", Json("v0.19.0", [], "https://github.com/someone/else/releases/download/v1/SleekHub.zip"));
        Assert.False((await Up().CheckAsync(Now, default))!.CanInstall);
        _web.Json("releases/latest", Json("v0.19.0", [], sum: "nope"));
        var r = await Up().CheckAsync(Now, default);
        Assert.False(r!.CanInstall);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Up().FetchAsync(r, _b.File("old", "a.exe"), null, default));
    }

    [Fact]
    public async Task The_project_may_change_its_name_but_the_page_must_be_on_GitHub()
    {
        _web.Json("releases/latest", Json("v0.19.0", [], "https://github.com/New-Name/Hub/releases/download/v0.19.0/SleekHub.zip", page: "https://github.com/New-Name/Hub/releases/tag/v0.19.0"));
        Assert.True((await Up().CheckAsync(Now, default))!.CanInstall);
        _web.Json("releases/latest", Json("v0.19.0", [], page: "https://evil.example/ovprlord/SleekHub/releases/tag/v0.19.0"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Up().CheckAsync(Now, default));
    }

    [Fact]
    public async Task A_bad_download_leaves_everything_as_it_was()
    {
        var exe = _b.File("old", "app", "SleekHub.exe");
        var dir = Path.GetDirectoryName(exe)!;
        byte[] good = Zip("SleekHub.exe", "new"), wrong = Zip("Other.exe", "new"), junk = Encoding.UTF8.GetBytes("not a zip");
        foreach (var (said, sent) in new[] { (good, wrong), (wrong, wrong), (junk, junk) })
        {
            _web.Json("releases/latest", Json("v0.19.0", said)).File(Url, sent);
            var r = await Up().CheckAsync(Now, default);
            await Assert.ThrowsAsync<IOException>(() => Up().FetchAsync(r!, exe, null, default));
            Assert.Equal([exe], Directory.GetFiles(dir));
        }
        Assert.ThrowsAny<IOException>(() => SelfUpdate.Swap(exe, Path.Combine(dir, "missing.new")));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    [Fact]
    public async Task A_full_or_missing_release_page_is_explained()
    {
        _web.Routes["releases/latest"] = (_, _) => new(System.Net.HttpStatusCode.Forbidden);
        Assert.Contains("hour", (await Assert.ThrowsAsync<InvalidOperationException>(() => Up().CheckAsync(Now, default))).Message);
        _web.Json("releases/latest", "[]");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Up().CheckAsync(Now, default));
    }
}
