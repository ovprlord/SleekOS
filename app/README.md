# SleekHub

A Windows 11 app that puts your games, your Minecraft instances, a performance monitor and a careful PC clean-up in one place.
Native C# and WPF on .NET 10. No adverts, no account, no usage tracking.

## Run it

Download it from the [newest release](https://github.com/ovprlord/SleekHub/releases/latest), or build it with the .NET 10 SDK:

```
cd app
dotnet publish src/SleekHub.App -c Release -r win-x64 -p:PublishSingleFile=true -o out
out\SleekHub.exe
```

It is one file and needs nothing installed. It is not code-signed, so Windows SmartScreen shows a warning the first time.
Settings, history and covers live in `%LOCALAPPDATA%\SleekHub`. Delete the exe and that folder to remove everything. Once a day SleekHub asks GitHub whether there is a new version (Settings, Updates and data). Nothing is downloaded until you press **Update**; it then checks the download, takes the old version's place and opens again. If you used it under its old name, SleekOS, your data stays in `%LOCALAPPDATA%\SleekOS`.

## What it does

| Section | |
|---|---|
| Home | Continue playing, pinned websites and apps, live readings, and a health list based only on things SleekHub checked |
| Game Library | Finds Steam, Epic, GOG, Xbox, Prism Launcher, Minecraft, EA, Ubisoft, Battle.net, Riot, Rockstar, Amazon, itch.io and Roblox games. Search, filter, sort, categories, favourites, playtime charts, a random pick, manual entries |
| Game Launcher | Type a name, press Enter. Prism instances in their own groups, modpack browsing and import |
| Your own modpacks | Makes a Prism instance for the version and loader you choose, offers only mods that fit, and adds the mods they need |
| Modpack tools | Share an instance as one `.mrpack` file, see which mods support another Minecraft version and make that copy, find the mod that crashes the game by turning half of them off at a time |
| Free games | What Epic and Steam give away now, and what Epic has next, with an optional reminder |
| Full screen and controller | Big covers, started with F11 or the controller's menu button. A controller works everywhere in SleekHub |
| Pages of other games | Save backups with restore, screenshots from Steam, Game Bar and recorders, Steam news |
| Minecraft pages | Turn mods on and off, install and update from Modrinth and CurseForge, for one installation or all at once, pages with pictures, description and every version, roll an update back, find missing or duplicate mods and add the missing ones, copy mods and settings to another installation, save mod sets and switch between them, resource packs and shaders, worlds with backups, servers with players online and ping, screenshots, and logs with the likely cause of a crash explained |
| Anime | Crunchyroll and Netflix shows in one list. Continue opens the next episode on the right service in your own browser, with air times, reminders and your own video files |
| Counter-Strike | Reads old and new crosshair codes with a pixel preview, turns old codes into ones CS2 takes, and makes practice setups. Keeps named copies of your settings, lists your demos and explains launch options |
| Tools: games | Wishlist with Steam prices, games you and your friends all own, cutting and shrinking recordings, your year in games as a picture, opening launchers at a set time so games update, every screenshot from every game in one place, weekly play limits with a friendly reminder, one feed of updates and news for your Steam games |
| Tools: Minecraft | Make a server from a modpack and run it with console, players and backups, see a world from above, a skin collection, how much memory each pack should have, which mods share a key, what mod updates change before you install them, hosting your world for friends with the Sleek Host mod, matching your mods to a friend's |
| Tools: watching | A watch list for series on Netflix, Disney+, Prime Video, Crunchyroll, HBO Max, Apple TV, Hulu and YouTube, with seasons, dates of new episodes and reminders. Continue opens the show on your service in your own browser |
| Tools: PC | Which program slows the PC down right now, whether lag comes from your Wi-Fi or your provider, numbers before and after optimizing, how your drives are doing and when they will be full, what was installed or updated since your PC ran well, a test for keyboard, mouse and controller, whether each screen runs as fast as it can |
| PC Optimizer | Startup apps, background apps, power plan, per-game profiles |
| Windows Debloater | Preinstalled apps, promotions, optional features and services, each with its reason, risk and way back |
| Performance Monitor | CPU, GPU, memory, disk, network, temperatures and programs |
| Cleanup Center | Temporary files, Recycle Bin, a map of your drive, large files, duplicate files, installed games by size |
| Restore Center | Everything SleekHub changed, with undo |
| Everywhere | Ctrl+K finds any game, pin, page or action. A shortcut of your choice can open the same search from any app. Right-click the taskbar icon for recent games. Optional reminders for breaks, heat and low disk space. Backup of SleekHub's own data to one file |

## Every kind of change it can make to Windows

Nothing below happens until you tick it and confirm. The list is closed: `SafetyPolicy.cs` holds it, and both the app and its administrator helper refuse anything else.

| Change | How | Undo |
|---|---|---|
| Stop a startup app | Removes its `Run` registry value, or moves its Startup shortcut to a backup folder | Exact value or file is put back |
| Turn off promotions, widgets, game recording | Policies documented by Microsoft (each item links to its page) | Previous value is put back |
| Set an optional service to manual | Documented service API, for a short fixed list | Previous start type |
| Turn off an optional Windows feature | Windows' own feature servicing, for a short fixed list | Turned on again; may need a restart |
| Change the power plan | Power API. A game profile switches it only while the game runs | Previous plan |
| Remove a preinstalled app | Windows package manager, for a fixed list | **Not undoable.** The Restore Center offers to reinstall from the Store |
| Clean temporary files | Deletes files older than a day in fixed folders | **Not undoable** |
| Start with Windows (off by default) | `Run` value for your account | The same switch |

**Never touched:** drivers and anything that belongs to one (graphics drivers, their services, startup entries and shader caches), Defender and other security software, the firewall, Windows Update, the Microsoft Store, anti-cheat, and game files. The exceptions for game folders are Minecraft content you install, update or remove yourself, and one practice file for Counter-Strike if you ask for it.

SleekHub runs without administrator rights. When a confirmed change needs them, a second copy starts through the normal Windows prompt, does that one batch, and closes.

## What it costs your PC

- Sensors are read at full speed only while the Performance Monitor is open, half as often for Home, and every ten seconds or slower elsewhere.
- Twenty seconds after you minimise or hide it, SleekHub drops its page and pictures, returns the memory, stops reading sensors, and asks Windows to run it in efficiency mode. Only playtime tracking continues.
- Settings › General shows what it is using right now and has a "Use fewer resources" switch.
- The exe is larger than it could be. A compressed one would unpack itself into memory at every start.
- A controller is read only while SleekHub is the window in front, never during a game.

## Limits

- **CPU temperature** is not available to ordinary Windows apps without a kernel driver, and SleekHub does not install one. It can read it from [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) if you run that with its web server on.
- **CurseForge** requires a personal API key (free, from console.curseforge.com). Paste it in Settings › Minecraft. Some authors block downloads by other apps; SleekHub then opens the mod's page.
- **Game Mode, graphics settings and Store-app startup** have no documented API. SleekHub opens the right Windows Settings page.
- **Restore points** depend on System Protection being on, and Windows makes at most one a day. SleekHub shows what actually happened.
- **Instances from the CurseForge and Modrinth apps** open the app, not the instance.
- **Playtime charts** use sessions SleekHub saw itself. Launchers share a total, not which days it came from.
- **Save backups** suggest folders by the game's name; you confirm the right one. Games that only save online cannot be backed up.
- **World backups** need the game closed. Restoring adds a new world and never replaces one.
- **Free games** use addresses the shops' own sites use, not official interfaces, so they can stop working. Steam does not say when a free offer ends.
- **Controllers** are Xbox ones and those that act like one. A PlayStation controller needs Steam or a similar program to do that.
- **Shared packs** link files Modrinth has and include the rest. Friends import the file in Prism Launcher or the Modrinth app.
- **Servers** need Java, which Prism and the Minecraft Launcher bring along. They stop when SleekHub closes, after saving the world. Friends outside your home need port forwarding or a tunnel, because SleekHub does not touch your router or firewall. Which mods are only for players comes from Modrinth and the mods themselves, and is sometimes wrong.
- **World map** reads Java Edition worlds from Minecraft 1.2 on. Blocks from mods get a colour guessed from their name.
- **Skins** are put on by you, on Minecraft's own page. SleekHub never asks for your account.
- **Clips** are made with the video tools in Windows. Unusual formats may need a codec from the Microsoft Store.
- **Update night** opens launchers and nothing more. Only Steam leaves a note about which updates are waiting.
- **Moving a game** is done by its launcher. SleekHub shows the way, and says so when a launcher has no such option.
- **Counter-Strike**: SleekHub never touches the running game. It only writes while the game is closed: your own settings when you restore a copy, and `sleekhub_practice.cfg` if you ask for it. Sizes from CS:GO-era crosshair codes are close, not exact. Steam Cloud can bring back older settings. Launch options are copied, not written.
- **Anime**: Crunchyroll and Netflix do not share what you watched, so episodes are marked by hand. Netflix opens on the show, not the episode, and its shows differ by country. SleekHub plays your own files with the codecs Windows has, without subtitles or a choice of sound language; use your own player for those.
- **AniList** supplies the show details through its free public API. It receives your searches and the numbers of the shows you follow, and no account. The API is free for non-commercial use only.
- **Play limits** only remind you, once a week for each limit. They never close or block a game. Only games SleekHub recognises count, and only while it is open or resting in the notification area.
- **Screenshots** are found where Steam, the Xbox Game Bar, NVIDIA, AMD and Minecraft put them. Other pictures in your Videos folder are left out, unless their folder carries a game's name.
- **Series**: services do not share what you watched, so episodes are marked by hand. Continue opens the show, its search or the service's start page, never the episode itself. SleekHub does not know what your plan or country includes.
- **TVmaze** supplies series details and pictures under CC BY-SA. It receives your searches and the numbers of the shows you follow, and no account.
- **Drive health** shows what Windows and the drives report. Many drives, above all USB ones, keep temperature, wear or hours to themselves, and Windows gives some of it only to administrators. The forecast needs two weeks of notes, taken once a day while SleekHub runs, and is a trend, not a promise.
- **What changed?** compares once a day, and only after you turn it on. The list stays on your PC and is not part of a SleekHub backup. Of the graphics driver only the version number is read.
- **Test your gear** keeps nothing you press. It listens to the keyboard only while its test area is active, and to the mouse only while the pointer is in it.
- **Screen check** changes nothing. It opens Windows' own display settings for that.
- **Game news** covers Steam games only.
- **Key conflicts** changes one line of `options.txt`, with a backup copy and undo, and only while the game is closed. Mods that keep keys in files of their own are not covered.
- **Play together** puts the Sleek Host mod into every modpack, new ones included, and tells you when it did. It fits Fabric, Quilt, Forge and NeoForge packs; a pack you take it out of stays without it, and Settings, Minecraft turns it off. Friends need not be on your Wi-Fi, but some routers and mobile connections cannot be reached; the page says what to do then.
- **Match a friend** exchanges a small file with mod names, versions and checksums. A friend's file is never used as a source of addresses; downloads come from Modrinth and CurseForge and are checked.
- **Wishlist prices** use addresses Steam's own site uses, which can change.
- **No FPS promises.** Closing background work helps a PC that is short of memory or processor time, and does little otherwise.

## Code

`src/SleekHub.Core` holds logic with no Windows dependency (scanners, mods, logs, change history). `src/SleekHub.Platform` holds Windows calls. `src/SleekHub.App` is the interface.

```
dotnet test tests/SleekHub.Core.Tests       # any OS
dotnet test tests/SleekHub.Windows.Tests    # Windows; changes the machine only if SLEEKHUB_CHANGE_MACHINE=1
```

Icons: [Lucide](https://lucide.dev), ISC licence. WebP pictures: [SkiaSharp](https://github.com/mono/SkiaSharp), MIT licence. SleekHub is not affiliated with Microsoft, Valve, Epic Games, Mojang, Prism Launcher, Modrinth or CurseForge.
