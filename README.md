# SleekHub

A free Windows 11 app for people who play. It puts the games from all your launchers in one library, manages the mods in your Minecraft instances, and cleans up Windows with changes you can undo. Open source, no account, no ads, no tracking.

### [⬇ Download SleekHub for Windows 11](https://github.com/ovprlord/SleekHub/releases/latest/download/SleekHub.zip)

About 78 MB, 64-bit. Unzip it and open `SleekHub.exe`. There is nothing to install.

[Website](https://ovprlord.github.io/SleekHub/) · [What's new](https://github.com/ovprlord/SleekHub/releases) · [Report a problem](https://github.com/ovprlord/SleekHub/issues)

![The mods page of a Prism Launcher instance in SleekHub, halfway through finding out which mod crashes the game](img/mods.webp)

## What it does

**Game library.** Finds installed games from Steam, Epic Games, GOG, Xbox, EA, Ubisoft, Battle.net, Riot, Rockstar, Amazon, itch.io, Roblox, Prism Launcher and the Minecraft Launcher. Counts playtime, backs up saves, and lists the free games on Epic and Steam.

**Minecraft mod manager.** Works directly on your Prism Launcher instances, and on those from the CurseForge app, the Modrinth app and the official launcher.

- Install mods, resource packs and shaders from Modrinth and CurseForge. The mods a mod needs come with it.
- Update a whole modpack, and go back if the new version is worse.
- Find the mod that crashes your game, and mods that are missing, duplicated or use the same key.
- See which of your mods are ready for a newer Minecraft version, then make a copy of the instance for it.
- Read crash logs, back up worlds, and share a modpack as one `.mrpack` file.

![Checking which mods of a 1.21.1 instance are ready for Minecraft 26.4.1](img/update.webp)

**Windows debloater and clean-up.** Remove preinstalled apps, turn off promotions and startup programs, and delete temporary and duplicate files. Every item says what it is, what you lose and whether it can be undone. Nothing is ticked for you.

![The Windows Debloater page](img/debloater.webp)

**And more.** CPU, memory, GPU and network monitor, Counter-Strike 2 settings and demos, clips, an anime and series list, and pinned websites and apps.

## Is it safe?

- SleekHub is not code signed, so Windows SmartScreen will probably warn you the first time. Choose *More info*, then *Run anyway*. Each release lists the SHA-256 of its files, so you can check that yours is the same.
- It is open source, so anyone can check the [code](app). Its closed list of allowed Windows changes is in [`SafetyPolicy.cs`](app/src/SleekHub.Core/Changes/SafetyPolicy.cs).
- It never touches drivers, Defender, the firewall, Windows Update or anti-cheat.
- It runs without administrator rights and asks when a change needs them.
- Most changes to Windows can be undone in the Restore Center. Removing an app and cleaning files cannot, and SleekHub says so first.

## Play Minecraft with friends: Sleek Host

Sleek Host is our Minecraft mod for opening your own world to friends over the internet, without an account or a rented server. SleekHub puts it into your modpacks by itself, and you can turn that off.

Without SleekHub, download [`sleek-host.jar`](https://github.com/ovprlord/SleekHub/releases/latest/download/sleek-host.jar) and put it in the `mods` folder. It is one file for Fabric and Quilt (1.14 and newer), Forge (1.7.10 and newer) and NeoForge (1.20.1 and newer).

Connections go straight from PC to PC. Some routers and mobile connections block that, and the mod says so when it looks likely.

## Good to know

- CurseForge needs your own free API key. Modrinth works without one.
- From version 0.18.0, SleekHub looks for new versions once a day and updates when you press Update. Older versions: close SleekHub and replace `SleekHub.exe`. Your data stays.

## Source code

The code is in [`app`](app), with a [technical description](app/README.md) of everything the program can change in Windows. Pull requests are welcome.

SleekHub is open source: Copyright © 2026 UhmRaf, [GNU General Public License v3.0](LICENSE). You may use, change and share it. If you release your own version, its source code has to be public under the same license. The license covers the code, not the SleekHub name and logo, so give your version its own. SleekHub comes without any warranty.

Parts made by others keep their own licenses, listed in [THIRD-PARTY.md](THIRD-PARTY.md).

To build it you need Windows and the .NET 10 SDK:

```
cd app
dotnet publish src/SleekHub.App -c Release -r win-x64 -p:PublishSingleFile=true -o out
```

Not affiliated with or endorsed by Microsoft, Mojang, Valve, Epic Games, Prism Launcher, Modrinth, CurseForge or any other company named here.
