# Opens SleekHub with a separate data folder, clicks through it, saves a picture of each page and reports start-up time, memory and idle CPU.
# Adds a sample Prism Launcher instance when Prism is not installed. Meant for CI. With -Log, small pictures are also written to the log as base64.
param([string]$Exe, [string]$Out = 'shots', [switch]$Log = $true, [switch]$Small, [ValidateSet('all', 'pages', 'tools', 'new', 'update')][string]$Part = 'all')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Mouse { [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, nint e); [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
'@
[void][Mouse]::SetProcessDPIAware()
if (-not $Small) { try { Set-DisplayResolution -Width 1920 -Height 1080 -Force | Out-Null; Start-Sleep 3 } catch { "Resolution unchanged: $_" } }
"SCREEN $([Windows.Forms.Screen]::PrimaryScreen.Bounds)"
New-Item -ItemType Directory -Force $Out | Out-Null

if ($env:CI) {
    if ($env:JAVA_HOME_21_X64) { $env:JAVA_HOME = $env:JAVA_HOME_21_X64 }
    $p = "$env:APPDATA\PrismLauncher"; $app = "$env:LOCALAPPDATA\Programs\PrismLauncher"
    if (-not (Test-Path $p)) {
        New-Item -ItemType Directory -Force "$p\instances\Sample\minecraft\logs", "$p\instances\Sample\minecraft\mods", $app | Out-Null
        Copy-Item "$env:WINDIR\System32\cmd.exe" "$app\prismlauncher.exe"
        Set-Content "$p\prismlauncher.cfg" "[General]`nInstanceDir=instances"
        Set-Content "$p\instances\Sample\instance.cfg" "[General]`nInstanceType=OneSix`nname=Fabric Sample`ntotalTimePlayed=5400`nlastLaunchTime=1760000000000"
        Set-Content "$p\instances\Sample\mmc-pack.json" '{"components":[{"uid":"net.minecraft","version":"1.21.1"},{"uid":"net.fabricmc.fabric-loader","version":"0.16.9"}],"formatVersion":1}'
        New-Item -ItemType Directory -Force "$p\instances\Sample\minecraft\saves\Hilltop\region", "$p\instances\Sample\minecraft\screenshots" | Out-Null
        [IO.File]::WriteAllBytes("$p\instances\Sample\minecraft\saves\Hilltop\level.dat", [Convert]::FromBase64String('H4sIAMTsLWsC/+NiYOBiYHFJLEnkYOD0SS1LzfFLzE1l4PHIzMkpyS9QcEosTmVm4HAHCoZUFqQyAAELA5dPYnFJQE5iZWoKAwPj7MAJh4DCABuuXWtKAAAA'))
        [IO.File]::WriteAllBytes("$p\instances\Sample\minecraft\saves\Hilltop\region\r.0.0.mca", (New-Object byte[] 2000000))
        1..5 | ForEach-Object { $b = New-Object Drawing.Bitmap 1280, 720; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::FromArgb(30 * $_, 90, 200 - 30 * $_)); $g.Dispose(); $b.Save("$p\instances\Sample\minecraft\screenshots\2026-12-0$($_)_12.00.00.png"); $b.Dispose() }
        [IO.File]::WriteAllBytes("$p\instances\Sample\minecraft\servers.dat", [Convert]::FromBase64String('CgAACQAHc2VydmVycwoAAAACCAAEbmFtZQANUHVibGljIHNlcnZlcggAAmlwAAtoeXBpeGVsLm5ldAAIAARuYW1lAA1DbG9zZWQgc2VydmVyCAACaXAACzEyNy4wLjAuMToxAAA='))
        [IO.File]::WriteAllBytes("$p\instances\Sample\minecraft\mods\rei.jar", [Convert]::FromBase64String('UEsDBBQAAAAIAAEmmV3s6s4yUwAAAF8AAAAPAAAAZmFicmljLm1vZC5qc29uq1bKTFGyUlAqSs1U0lFQykvMTQVxg/JL0zNyKhVc80AMBc+S1NxikHxZalFxZn4eSIkhiJ+SWpCal1IM5FcrJefkl2ToJufnpWWmgxRoKdXWAgBQSwECFAMUAAAACAABJpld7OrOMlMAAABfAAAADwAAAAAAAAAAAAAAgAEAAAAAZmFicmljLm1vZC5qc29uUEsFBgAAAAABAAEAPQAAAIAAAAAAAA=='))
        New-Item -ItemType Directory -Force "$p\instances\Sample\minecraft\resourcepacks" | Out-Null
        [IO.File]::WriteAllBytes("$p\instances\Sample\minecraft\resourcepacks\Sample Pack.zip", [Convert]::FromBase64String('UEsDBBQAAAAIAAEmmV1rqdZqNgAAAD0AAAALAAAAcGFjay5tY21ldGGrVipITM5WslKoBjPi0/KLchNLgHxjEx0FpZTU4uSizIKSzPw8oJCSo0JxYm5BTqoCWE9tLQBQSwECFAMUAAAACAABJplda6nWajYAAAA9AAAACwAAAAAAAAAAAAAAgAEAAAAAcGFjay5tY21ldGFQSwUGAAAAAAEAAQA5AAAAXwAAAAAA'))
        # The oldest Mod Menu for this version, so there is a real update to find and install.
        try {
            $v = Invoke-RestMethod 'https://api.modrinth.com/v2/project/modmenu/version?loaders=%5B%22fabric%22%5D&game_versions=%5B%221.21.1%22%5D' -UserAgent 'SleekHub-ui-check'
            $f = $v[-1].files[0]; Invoke-WebRequest $f.url -OutFile "$p\instances\Sample\minecraft\mods\$($f.filename)" -UserAgent 'SleekHub-ui-check'; "OLD MOD $($f.filename) of $($v.Count) versions"
        } catch { "OLD MOD not downloaded: $_" }
        # A Steam game, for the pages that games outside Minecraft have.
        $st = "$env:LOCALAPPDATA\SampleSteam"; New-Item -ItemType Directory -Force "$st\steamapps\common\Team Fortress 2", "$HOME\Saved Games\Team Fortress 2" | Out-Null
        Copy-Item "$env:WINDIR\System32\cmd.exe" "$st\steam.exe"; Set-Content "$HOME\Saved Games\Team Fortress 2\slot1.sav" 'one'
        Set-Content "$st\steamapps\libraryfolders.vdf" "`"libraryfolders`"`n{`n`"0`"`n{`n`"path`" `"$($st.Replace('\','\\'))`"`n}`n}"
        Set-Content "$st\steamapps\appmanifest_440.acf" "`"AppState`"`n{`n`"appid`" `"440`"`n`"name`" `"Team Fortress 2`"`n`"StateFlags`" `"4`"`n`"installdir`" `"Team Fortress 2`"`n`"SizeOnDisk`" `"26000000000`"`n}"
        New-Item 'HKCU:\Software\Valve\Steam' -Force | Out-Null; Set-ItemProperty 'HKCU:\Software\Valve\Steam' SteamPath $st
        $b = New-Object byte[] 3000000; (New-Object Random 1).NextBytes($b); New-Item -ItemType Directory -Force "$HOME\Videos\old" | Out-Null
        'clip.mp4', 'old\clip copy.mp4' | ForEach-Object { [IO.File]::WriteAllBytes("$HOME\Videos\$_", $b); Start-Sleep -Milliseconds 50 }
        Copy-Item "$PSScriptRoot\..\tests\samples\clip.mp4" "$HOME\Videos\Good moment.mp4"; (Get-Item "$HOME\Videos\Good moment.mp4").LastWriteTime = (Get-Date).AddMinutes(1)
        Set-Content "$p\instances\Sample\minecraft\logs\latest.log" "[12:00:00] [main/INFO]: Loading Minecraft 1.21.1`n[12:00:01] [main/ERROR]: java.lang.OutOfMemoryError: Java heap space"
    }
}

$data = Join-Path ([IO.Path]::GetTempPath()) ("sleekhub-ui-" + [guid]::NewGuid().ToString('N'))
$sw = [Diagnostics.Stopwatch]::StartNew()
$proc = Start-Process (Resolve-Path $Exe) -ArgumentList '--data', $data -PassThru
$auto = [Windows.Automation.AutomationElement]; $scope = [Windows.Automation.TreeScope]
$win = $null
while (-not $win -and $sw.Elapsed.TotalSeconds -lt 60) {
    if ($proc.HasExited) { throw "SleekHub closed with code $($proc.ExitCode)" }
    $c = New-Object Windows.Automation.AndCondition((New-Object Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $proc.Id)), (New-Object Windows.Automation.PropertyCondition($auto::NameProperty, 'SleekHub')))
    $win = $auto::RootElement.FindFirst($scope::Children, $c); if (-not $win) { Start-Sleep -Milliseconds 50 }
}
if (-not $win) { throw 'No window after 60 s' }
"FIRST START $([int]$sw.ElapsedMilliseconds) ms"
Start-Sleep 8
$proc.Refresh(); "FRESH MEMORY $([int]($proc.PrivateMemorySize64 / 1MB)) MB private, $([int]($proc.WorkingSet64 / 1MB)) MB working set"

$failed = @()
# -Last picks the front-most match, for a dialog button that shares its name with a window button. The window's own X is never meant: a dialog's Close can be greyed out for a moment.
function Click([string]$name, [int]$wait = 1500, [switch]$Last) {
    $e = $null
    for ($i = 0; $i -lt 20 -and -not $e; $i++) {
        $cond = if ($name.EndsWith('*')) { New-Object Windows.Automation.PropertyCondition($auto::ControlTypeProperty, [Windows.Automation.ControlType]::Button) } else { New-Object Windows.Automation.PropertyCondition($auto::NameProperty, $name) }
        $all = $win.FindAll($scope::Descendants, $cond) | Where-Object { $_.Current.Name -like $name }
        $e = $all | Where-Object { -not $_.Current.IsOffscreen -and $_.Current.IsEnabled -and $_.Current.ControlType.ProgrammaticName -ne 'ControlType.Text' -and -not ($Last -and $_.Current.BoundingRectangle.Y -lt $win.Current.BoundingRectangle.Y + 34) } | Select-Object -First $(if ($Last) { 99 } else { 1 }) | Sort-Object { $_.Current.BoundingRectangle.Y } -Descending | Select-Object -First 1
        if (-not $e) { Start-Sleep -Milliseconds 250 }
    }
    if (-not $e) { $script:failed += "click '$name'"; "NOT FOUND: $name"; return }
    $r = $e.Current.BoundingRectangle
    [void][Mouse]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); Start-Sleep -Milliseconds 60
    [Mouse]::mouse_event(2, 0, 0, 0, 0); [Mouse]::mouse_event(4, 0, 0, 0, 0); Start-Sleep -Milliseconds $wait
}
function Shot([string]$name) {
    if ($proc.HasExited) { "CLOSED with code $($proc.ExitCode)"; Get-Content "$data\logs\sleekhub.log" | Select-Object -Last 40 | Write-Host; throw "SleekHub closed before '$name'" }
    $r = $win.Current.BoundingRectangle; $w = [int]$r.Width; $h = [int]$r.Height
    if ($w -lt 1 -or $h -lt 1) { if ($name -eq 'update-loading') { 'The update was faster than the picture'; return }; throw "The window was gone before '$name'" }
    $b = New-Object Drawing.Bitmap $w, $h; $g = [Drawing.Graphics]::FromImage($b); $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $b.Size); $g.Dispose()
    $b.Save((Join-Path (Resolve-Path $Out) "$name.png"))
    if ($Log) {
        $k = [Math]::Min(1, 1000 / $w); $s = New-Object Drawing.Bitmap $b, ([int]($w * $k)), ([int]($h * $k)); $m = New-Object IO.MemoryStream
        $enc = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'; $q = New-Object Drawing.Imaging.EncoderParameters 1; $q.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality), 72L
        $s.Save($m, $enc, $q); $t = [Convert]::ToBase64String($m.ToArray())
        for ($i = 0; $i -lt $t.Length; $i += 4000) { "IMG $name $($t.Substring($i, [Math]::Min(4000, $t.Length - $i)))" }
    }
}

Shot 'home'
if ($Part -eq 'update') {
    # The exe given here says it is an old version, so the newest public release is a real update for it. Everything is real: the download, the swap and the restart.
    $path = $proc.MainModule.FileName; $was = (Get-Item $path).VersionInfo.ProductVersion
    Click 'Settings' 1500; Click 'Updates and data' 1000; Click 'Check now' 5000; Shot 'update-found'; Click 'Update' 1500; Shot 'update-ask'; Click 'Update' 1500 -Last; Shot 'update-loading'
    if (-not $proc.WaitForExit(120000)) { Shot 'update-stuck'; $failed += 'the old version did not close'; Stop-Process -Id $proc.Id } else { "OLD CLOSED with code $($proc.ExitCode)" }
    Start-Sleep 6
    $now = Get-Process SleekHub -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $path }
    "UPDATED from $was to $((Get-Item $path).VersionInfo.ProductVersion), running: $($now.Count), files: $((Get-ChildItem (Split-Path $path) -Name) -join ' | ')"
    if ((Get-Item $path).VersionInfo.ProductVersion -eq $was) { $failed += 'the program was not replaced' }
    if (-not $now) { $failed += 'the new version is not running' } else { $now | Stop-Process }
    Get-Content "$data\logs\sleekhub.log" | Select-Object -Last 30
    if ($failed) { throw "Failed: $($failed -join ', ')" }
    exit 0
}
if ($Part -in 'all', 'pages') {
foreach ($p in 'Game Library', 'Game Launcher', 'Tools', 'Anime', 'PC Optimizer', 'Windows Debloater', 'Performance Monitor', 'Cleanup Center', 'Restore Center', 'Settings') { Click $p $(if ($p -match 'Debloater|Monitor|Optimizer') { 9000 } else { 3000 }); Shot ($p -replace ' ', '-').ToLower() }
Click 'Game Launcher'; Click 'Fabric Sample' 2500; Click 'Get mods' 6000; Shot 'get-mods'; Click 'Logs' 2000; Shot 'logs'
Click 'Screenshots' 2500; Shot 'screenshots'
Click 'Mods' 2000; Click 'Mod sets' 1000; [Windows.Forms.SendKeys]::SendWait('All on{ENTER}'); Start-Sleep 1; Shot 'mod-sets'; Click 'Close' 1000 -Last
Click 'Find problems' 2000; Shot 'mod-problems'; Click 'Find it' 5000; Shot 'find-missing'
Click 'Mods' 2000; Shot 'mods'; Click 'Add what is missing' 6000; Shot 'missing-ask'; Click 'Install*' 9000; Shot 'missing-done'
"MISSING $((Get-ChildItem "$env:APPDATA\PrismLauncher\instances\Sample\minecraft\mods" -File -Name) -join ' | ')"
$mods = "$env:APPDATA\PrismLauncher\instances\Sample\minecraft\mods"; $before = (Get-ChildItem $mods -File -Name | Sort-Object) -join ' | '
Click 'Find the bad mod' 1500; Shot 'hunt-ask'; Click 'Start' 3000 -Last; Shot 'hunt'; "HUNT 1 $((Get-ChildItem $mods -File -Name) -join ' | ')"
Click 'It works' 2500; Shot 'hunt-next'; "HUNT 2 $((Get-ChildItem $mods -File -Name) -join ' | ')"; Click $(if ($win.FindFirst($scope::Descendants, (New-Object Windows.Automation.PropertyCondition($auto::NameProperty, 'Turn it back on')))) { 'Turn it back on' } else { 'Stop and put all mods back' }) 2500
$after = (Get-ChildItem $mods -File -Name | Sort-Object) -join ' | '; if ($after -ne $before) { $failed += 'mods not put back'; "BEFORE $before AFTER $after" } else { 'HUNT all put back' }
Click 'Will it update?' 9000; Shot 'will-it-update'; Click 'Make a*' 1500; Shot 'make-copy-ask'; Click 'Make it' 12000 -Last; Shot 'copy-made'
"COPY $((Get-ChildItem "$env:APPDATA\PrismLauncher\instances\Fabric Sample *\minecraft\mods" -File -Name) -join ' | ')"
Click 'Game Launcher' 1500; Click 'Fabric Sample' 2500; Click 'Mods' 2500
$pack = Join-Path ([IO.Path]::GetTempPath()) "ui-$([guid]::NewGuid().ToString('N')).mrpack"
Click 'Share' 1500; Shot 'share'; Click 'Save the file' 3000; [Windows.Forms.SendKeys]::SendWait("$pack{ENTER}"); Start-Sleep 6; Shot 'shared'; Click 'Close' 1000 -Last
if (Test-Path $pack) { Add-Type -AssemblyName System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::OpenRead($pack); "SHARED $($z.Entries.FullName -join ' | ')"; $z.Dispose() } else { $failed += 'shared pack' }
Click 'About Mod Menu' 7000; Shot 'mod-page'; Click 'What changed' 2500; Shot 'mod-changes'; Click 'Back' 2500; Click 'Packs' 1500; Shot 'packs'
Click 'Worlds and servers' 6000; Shot 'servers'; Click 'Backups' 1000; Click 'Back up now' 3000; Click 'Restore as new world' 3000; Shot 'backups'; Click 'Close' 1000 -Last
"SAVES $((Get-ChildItem "$env:APPDATA\PrismLauncher\instances\Sample\minecraft\saves" -Name) -join ' | ')"
Click 'Game Launcher' 1500; Click 'Free games' 7000; Shot 'free-games'; Click 'Back' 1500; Click 'Full screen' 2500; Shot 'full'; [Windows.Forms.SendKeys]::SendWait('{RIGHT}'); Start-Sleep 1; [Windows.Forms.SendKeys]::SendWait('{TAB}'); Start-Sleep 1; Shot 'full-next'; [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 2; Shot 'full-left'
Click 'Game Library' 1500; Click 'Playtime' 1500; Shot 'playtime'; Click 'Game Library' 1500; Click 'Pick for me' 1500; Shot 'pick'; Click 'Cancel' 1000 -Last
Click 'Game Launcher' 1500; Click 'Mod updates' 9000; Shot 'mod-updates'; Click 'Update everything' 1000; Shot 'mod-updates-ask'; Click 'Update' 9000 -Last; Shot 'mod-updates-done'
"MODS $((Get-ChildItem "$env:APPDATA\PrismLauncher\instances\Sample\minecraft\mods" -File -Name) -join ' | ')"
Click 'Game Launcher' 1500; Click 'New modpack' 6000; [Windows.Forms.SendKeys]::SendWait('CI pack'); Start-Sleep 1; Shot 'new-pack'; Click 'Create' 8000; Shot 'new-pack-made'
Click 'Search by name' 500; [Windows.Forms.SendKeys]::SendWait('mod menu'); Start-Sleep 5; Shot 'new-pack-search'; Click 'Install' 5000; Shot 'new-pack-needs'; Click 'Install*' 9000; Click 'Mods' 3000; Shot 'new-pack-mods'
"NEW PACK $((Get-ChildItem "$env:APPDATA\PrismLauncher\instances\CI pack\minecraft\mods" -File -Name) -join ' | ')"
foreach ($i in 'Sample', 'CI pack') { if (-not (Test-Path "$env:APPDATA\PrismLauncher\instances\$i\minecraft\mods\sleek-host-*.jar")) { $failed += "no Sleek Host in $i" } }
Click 'Copy to another instance' 3000; Shot 'copy-to'; Click 'Copy' 3000; Shot 'copied'; Click 'Close' 1000 -Last
Click 'Game Library' 1500; Click 'Team Fortress 2' 2000; Click 'News' 5000; Shot 'news'; Click 'Saves' 2000; Click 'Use' 1000; Click 'Back up now' 2500; Shot 'saves'; Click 'Restore' 1000; Click 'Restore' 3000; Shot 'saves-restored'
"SAVED GAME $((Get-ChildItem "$HOME\Saved Games" -Recurse -File -Name) -join ' | ')"
Click 'Cleanup Center' 1500; Click 'Games' 2500; Shot 'games-size'; Click 'Duplicates' 1000; Click 'Drive or folder' 500; [Windows.Forms.SendKeys]::SendWait('{END}{ENTER}'); Start-Sleep 1; Click 'Find duplicates' 9000; Click 'Tick all but the oldest' 1000; Shot 'duplicates'
Click 'Move 1 file to the Recycle Bin (2.9 MB)' 1000; Shot 'duplicates-ask'; Click 'Move to Recycle Bin' 3000 -Last; Shot 'duplicates-done'
"VIDEOS $((Get-ChildItem "$HOME\Videos" -Recurse -File -Name) -join ' | ')"
$bak = Join-Path ([IO.Path]::GetTempPath()) "ui-$([guid]::NewGuid().ToString('N')).sleekhub"
Click 'Settings' 1500; Click 'Updates and data' 1000; Click 'Save a backup' 2500; [Windows.Forms.SendKeys]::SendWait("$bak{ENTER}"); Start-Sleep 3; Shot 'backup-saved'
"BACKUP $(if (Test-Path $bak) { (Get-Item $bak).Length } else { $failed += 'backup file'; 'missing' })"
Click 'Restore' 2500; [Windows.Forms.SendKeys]::SendWait("$bak{ENTER}"); Start-Sleep 3; Shot 'restore-ask'; Click 'Replace' 3000 -Last; Shot 'restored'
Click 'General' 1000; Click 'Search shortcut' 500; [Windows.Forms.SendKeys]::SendWait('^%j'); Start-Sleep 1; [Windows.Forms.SendKeys]::SendWait('^%j'); Start-Sleep 1; Shot 'shortcut'; [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1
[Windows.Forms.SendKeys]::SendWait('^k'); Start-Sleep 1; [Windows.Forms.SendKeys]::SendWait('clean'); Start-Sleep 1; Shot 'search'; [Windows.Forms.SendKeys]::SendWait('{ENTER}'); Start-Sleep 2; Shot 'search-went'
Click 'Home' 2000; Click 'Quick Optimize' 12000; Shot 'quick-optimize'

}
# The Tools page
# A card can be below the edge of the window, where a mouse cannot reach it, so it is pressed the way a screen reader does.
function Tool([string]$name, [int]$wait = 2500) {
    Click 'Tools' 1200
    $e = $win.FindAll($scope::Descendants, (New-Object Windows.Automation.PropertyCondition($auto::NameProperty, $name))) | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' } | Select-Object -First 1
    if (-not $e) { $script:failed += "tool '$name'"; "NOT FOUND: tool $name"; return }
    $e.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds $wait
}
if ($Part -in 'all', 'new') {
Tool 'Screenshots' 3000; Shot 'pictures'; Tool 'Play limits' 1500; Click 'Set a limit for all games' 1000; Shot 'play-limits'
Tool 'Series' 2000; Shot 'series'; Click 'Find' 800; Click 'Find a series' 500; [Windows.Forms.SendKeys]::SendWait('stranger things{ENTER}'); Start-Sleep 5; Shot 'series-find'
Click 'Stranger Things' 4000; Shot 'series-show'; Click 'Start watching' 2000; Shot 'series-started'; Tool 'Series' 1500; Shot 'series-continue'
Tool 'Drive health' 6000; Shot 'drive-health'
Tool 'What changed?' 4000; Shot 'changed'; Click 'Keep an eye on changes' 9000; Shot 'changed-on'
Tool 'Test your gear' 1500; Click 'Keyboard test' 500; [Windows.Forms.SendKeys]::SendWait('w'); Start-Sleep 1; Shot 'gear'; [Windows.Forms.SendKeys]::SendWait('{ESC}{ESC}'); Click 'Mouse' 800; Click 'Mouse test' 800; Shot 'gear-mouse'; Click 'Controller' 1000; Shot 'gear-controller'
Tool 'Screen check' 2500; Shot 'screens'
Tool 'Game news' 5000; Shot 'game-news'; Tool 'Key conflicts' 3000; Shot 'key-conflicts'; Tool 'What mod updates change' 7000; Shot 'mod-news'
Tool 'Play together' 2500; Shot 'play-together'; Tool 'Match a friend' 2500; Shot 'match'
Tool 'Counter-Strike' 2500; Shot 'cs'; Click 'Save this crosshair' 1500; Shot 'cs-saved'; Click 'Practice' 1000; Shot 'cs-practice'; Click 'Demos' 1000; Shot 'cs-demos'; Click 'Launch options' 1000; Shot 'cs-launch'
Click 'Anime' 2500; Click 'Discover' 9000; Shot 'anime-discover'; Click 'Netflix' 2500; Shot 'anime-netflix'; Click 'All' 1500
Click 'Find an anime' 500; [Windows.Forms.SendKeys]::SendWait('frieren{ENTER}'); Start-Sleep 6; Shot 'anime-search'; Click 'Frieren*' 3000; Shot 'anime-show'; Click 'Start watching' 2000; Shot 'anime-started'
Click 'Anime' 2000; Click 'Continue' 1500; Shot 'anime-continue'; Click 'Airing' 1500; Shot 'anime-airing'
}
if ($Part -in 'all', 'tools') {
Tool 'Why is it slow?' 9000; Shot 'slow'
Tool 'Connection test' 16000; Shot 'connection'
Tool 'Before and after' 1000; Click 'Measure now' 13000; Click 'Measure now' 13000; Shot 'measure'
Tool 'Wishlist' 1000; Click 'Find a game on Steam' 500; [Windows.Forms.SendKeys]::SendWait('portal{ENTER}'); Start-Sleep 4; Click 'Add' 1500; Shot 'wishlist'
Tool 'Clips' 4000; Shot 'clips'; Click 'Cut or shrink' 4000; Shot 'clip'; Click 'Save a copy' 12000; Shot 'clip-saved'
Tool 'Your year' 1500; Shot 'year'
Tool 'Update night' 2500; Shot 'update-night'
Tool 'Game night' 1500; Shot 'game-night'
Tool 'Pack memory' 2500; Shot 'pack-memory'
Tool 'Skins' 1500; Click "Player's name" 500; [Windows.Forms.SendKeys]::SendWait('jeb_{ENTER}'); Start-Sleep 5; Shot 'skins'
Tool 'Server maker' 1500; Click 'New server' 6000; Shot 'server-new'; Click "I accept Minecraft's licence (EULA), which every server needs" 500; Click 'Make the server' 45000; Shot 'server-made'; Click 'Start' 50000; Shot 'server-runs'; Click 'Stop' 15000; Shot 'server-stopped'
Tool 'World map' 6000; Shot 'world-map'
}
if ($Part -in 'all', 'pages') {
Click 'Home' 1500; Click 'Pin a website or app' 1000; Click 'App on this PC' 5000; Shot 'pin-app'; Click 'Cancel' 1000
Click 'Game Launcher' 1000; Click 'Browse modpacks' 6000; Shot 'modpacks'
}
Click 'Home' 1000
function Usage([string]$what, [int]$seconds = 15) {
    $proc.Refresh(); $cpu = $proc.TotalProcessorTime.TotalMilliseconds; Start-Sleep $seconds; $proc.Refresh()
    "$what CPU $([Math]::Round(($proc.TotalProcessorTime.TotalMilliseconds - $cpu) / ($seconds * 1000) / [Environment]::ProcessorCount * 100, 3))% of the PC, MEMORY $([int]($proc.PrivateMemorySize64 / 1MB)) MB private, $([int]($proc.WorkingSet64 / 1MB)) MB working set"
}
Usage 'IDLE'
Click 'Minimise' 26000
Usage 'RESTING'
$win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState('Normal'); Start-Sleep 2; Shot 'after-rest'
Click 'Close' 4000
if (-not $proc.HasExited) { $failed += 'closing'; Stop-Process -Id $proc.Id }
"--- app log ---"; Get-Content "$data\logs\sleekhub.log" | Select-Object -Last 80
$sw.Restart(); $again = Start-Process (Resolve-Path $Exe) -ArgumentList '--data', $data -PassThru; [void]$again.WaitForInputIdle(30000)
"SECOND START $([int]$sw.ElapsedMilliseconds) ms"; Start-Sleep 2; Stop-Process -Id $again.Id
# After an update: the new copy waits until the old one is gone, then opens.
$old = Start-Process ping.exe -ArgumentList '-n', '7', '127.0.0.1' -PassThru -WindowStyle Hidden
$new = Start-Process (Resolve-Path $Exe) -ArgumentList '--updated', $old.Id, '--data', $data -PassThru; Start-Sleep 3; $new.Refresh()
$early = $new.MainWindowHandle -ne 0; Start-Sleep 9; $new.Refresh()
if ($early -or $new.MainWindowHandle -eq 0) { $failed += 'opening after an update' } else { 'WAITED for the old copy' }
Stop-Process -Id $new.Id
if ($env:CI) {
    # Without --data: the real single-instance path, and a game started from the taskbar list.
    $one = Start-Process (Resolve-Path $Exe) -PassThru; Start-Sleep 12
    $two = Start-Process (Resolve-Path $Exe) -ArgumentList '--play', '999999' -PassThru
    if (-not $two.WaitForExit(10000)) { $failed += 'second copy did not hand over'; Stop-Process -Id $two.Id }
    Start-Sleep 2; Stop-Process -Id $one.Id
    $appLog = Get-Content "$env:LOCALAPPDATA\SleekHub\logs\sleekhub.log"
    if (-not ($appLog -match 'Asked to play game 999999')) { $failed += 'play request did not arrive' } else { 'HAND-OVER ok' }
    $appLog | Select-String 'Taskbar list' | ForEach-Object { $failed += 'taskbar list'; "$_" }
}
if ($failed) { throw "Failed: $($failed -join ', ')" }
