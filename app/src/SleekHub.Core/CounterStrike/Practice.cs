namespace SleekHub.Core.CounterStrike;

public enum PracticeBots { None, Standing, Normal }

/// <summary>What a practice match should be like, as the console commands that make it so. They only work in a match the user hosts.</summary>
public sealed record Practice
{
    public bool Time { get; init; } = true;
    public bool Money { get; init; } = true;
    public bool Ammo { get; init; } = true;
    public bool Grenades { get; init; } = true;
    public bool Impacts { get; init; }
    public bool Heal { get; init; }
    public PracticeBots Bots { get; init; }

    public IReadOnlyList<string> Commands()
    {
        var l = new List<string> { "sv_cheats 1", "mp_autoteambalance 0", "mp_limitteams 0" };
        if (Time) l.AddRange(["mp_freezetime 0", "mp_roundtime 60", "mp_roundtime_defuse 60", "mp_roundtime_hostage 60"]);
        if (Money) l.AddRange(["mp_maxmoney 65535", "mp_startmoney 65535", "mp_afterroundmoney 65535", "mp_buytime 9999", "mp_buy_anywhere 1"]);
        if (Ammo) l.Add("sv_infinite_ammo 1");
        if (Grenades) l.AddRange(["ammo_grenade_limit_total 5", "sv_grenade_trajectory_prac_pipreview 1", "sv_grenade_trajectory_prac_trailtime 8"]);
        if (Impacts) l.Add("sv_showimpacts 1");
        if (Heal) l.Add("sv_regeneration_force_on 1");
        l.AddRange(Bots switch
        {
            PracticeBots.Standing => ["bot_stop 1", "bot_dont_shoot 1"],
            PracticeBots.Normal => ["bot_stop 0", "bot_dont_shoot 0"],
            _ => new[] { "bot_quota 0", "bot_kick" },
        });
        l.AddRange(["mp_warmup_end", "mp_restartgame 1"]);
        return l;
    }
    public string OneLine => string.Join("; ", Commands());
    public string File() => string.Join("\r\n", [CsFiles.Mark, "// Host a match of your own (Play > Practice), open the console and type: exec sleekhub_practice", "", .. Commands(), ""]);
}

public sealed record LaunchChoice(string Id, string Text, string Title, string Why);
public static class LaunchChoices
{
    public static readonly IReadOnlyList<LaunchChoice> All =
    [
        new("console", "-console", "Open the console at the start", "Useful for typing commands. It also needs the developer console turned on in the game's settings."),
        new("autoexec", "+exec autoexec", "Run autoexec.cfg at the start", "Only does something if you made a file called autoexec.cfg in the game's cfg folder."),
        new("nojoy", "-nojoy", "Leave out controller support", "Only if you never play with a controller."),
        new("novid", "-novid", "Skip the intro video", "Saves a few seconds at the start."),
    ];
    public static string Build(IEnumerable<string> ids, int? hz)
    {
        var on = ids.ToHashSet();
        return string.Join(" ", [.. All.Where(c => on.Contains(c.Id)).Select(c => c.Text), .. hz is > 0 and <= 1000 ? [$"-freq {hz}"] : Array.Empty<string>()]);
    }
}
