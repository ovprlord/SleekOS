namespace SleekHub.Core.Tests;

public sealed class OwnFolderTests : IDisposable
{
    private readonly Sandbox _b = new();
    public void Dispose() => _b.Dispose();

    [Fact]
    public void Data_from_the_old_name_is_used_and_new_users_get_the_new_one()
    {
        string old = Path.Combine(_b.Root, "SleekOS"), now = Path.Combine(_b.Root, "SleekHub");
        string In() => OwnFolder.In(_b.Root, OwnFolder.DatabaseBefore);
        Assert.Equal(now, In());
        Assert.Equal(Path.Combine(now, "sleekhub.db"), OwnFolder.Database(now));
        Directory.CreateDirectory(old); // left empty
        Assert.Equal(now, In());
        File.WriteAllText(Path.Combine(old, "sleekos.db"), "");
        Assert.Equal(old, In());
        Assert.Equal(Path.Combine(old, "sleekos.db"), OwnFolder.Database(old));
        Directory.CreateDirectory(now); // both: the one in use wins
        Assert.Equal(now, In());
    }

    [Fact]
    public void A_game_list_from_the_old_name_still_opens()
    {
        var text = SleekHub.Core.Games.GameNight.Write("Sam", [], DateTime.UtcNow);
        Assert.Equal("Sam", SleekHub.Core.Games.GameNight.Read(_b.File(text.Replace("sleekhub-games", "sleekos-games"), "list.json")).Name);
    }
}
