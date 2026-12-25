using System.Collections.Concurrent;
using System.IO;
using SleekHub.Core;
using SleekHub.Core.Minecraft;
using SleekHub.Core.Mods;

namespace SleekHub.App.Services;

/// <summary>The Minecraft servers that run right now. They belong to the app and not to a page, so they carry on while the user looks elsewhere.</summary>
public sealed class ServerRuns(ServerStore store, Func<IReadOnlyList<JavaHome>> javas, IAppLog log)
{
    private readonly ConcurrentDictionary<string, ServerRun> _runs = new();
    public event Action? Changed;
    public ServerRun? Get(string id) => _runs.GetValueOrDefault(id);
    public IReadOnlyList<ServerRun> Active => [.. _runs.Values.Where(r => r.State != ServerState.Stopped)];

    public ServerRun Start(ServerInfo s)
    {
        if (Get(s.Id) is { State: not ServerState.Stopped } r) return r;
        var java = JavaFinder.Pick(javas(), s.JavaMajor) ?? throw new ModException($"This server needs Java {s.JavaMajor}, and none was found on this PC. Start a Minecraft {s.Minecraft} pack once in Prism, which downloads the right one.");
        var run = ServerRun.Start(store, s, java);
        if (_runs.TryGetValue(s.Id, out var old)) old.Dispose();
        _runs[s.Id] = run;
        run.Changed += () => { if (run.State == ServerState.Stopped) log.Info($"Server {s.Id} stopped (code {run.ExitCode})"); Changed?.Invoke(); };
        log.Info($"Started server {s.Id} with {java.Exe}");
        Changed?.Invoke();
        return run;
    }

    /// <summary>Lets every server save and stop before SleekHub closes.</summary>
    public Task StopAllAsync(TimeSpan wait) => Task.WhenAll(Active.Select(r => r.StopAsync(wait)));
    public void Forget(string id) { if (_runs.TryRemove(id, out var r)) r.Dispose(); }
}
