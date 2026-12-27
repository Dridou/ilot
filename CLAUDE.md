# Ilot

A Dynamic Island–style notch for Windows, at the top of the screen. WPF, .NET 9, C#.

## Build and run
- `dotnet build -c Release` (the local `nuget.config` points at nuget.org).
- Output: `bin\Release\net9.0-windows10.0.19041.0\Ilot.exe`. Single instance (mutex): close Ilot before rebuilding in place, or build with `-o` elsewhere.
- `Ilot.exe --preview <folder>` saves a PNG of every state (compact, volume, medium, apps, fans, large, pulse, options) in purple with sample apps, fans and music, without touching the mouse (`--live-media`: real current track). README images in `docs/` come from it. Use it to check any visual change.

- Tests: `dotnet test tests/Ilot.Tests` (add `--artifacts-path <folder>` while Ilot is running). Every input another program can send must be covered there; GitHub runs them with a secret scan, CodeQL and a dependency audit.

## Files
- `MainWindow.xaml(.cs)`: the island (compact / volume HUD / hourly pulse / medium with 3 pages: gauges, apps, fans; large = all three on one screen, button top-right) and the right-click options panel.
- `Processes.cs`: per-app CPU / RAM / VRAM grouped by name, sampled only while visible.
- `Settings.cs`: settings in `%APPDATA%\Ilot\settings.json` (reads and migrates the old `reglages.json` and its French values).
- `Native.cs`: Windows calls (passive window, fullscreen, CPU, RAM, VRAM via PDH `GPU Adapter Memory` and per-process `GPU Process Memory \ Local Usage`).
- `FanClient.cs`: talks to the `IlotFans` service over the local pipe `IlotFans` (GET / SET n / AUTO only).
- `IlotFans/`: Windows service (LocalSystem) reading and setting fans via LibreHardwareMonitorLib 0.9.6 + PawnIO. 25 % floor, 100 % above 85 °C, back to BIOS after 20 s without Ilot. Only Super I/O headers follow the slider; GPU stays auto. Installed to `C:\Program Files\Ilot\IlotFans`. Update: `dotnet publish IlotFans -c Release -o IlotFans\publish` then `IlotFans\install.ps1` as admin.
- `MusicVolume.cs`: reads and sets the volume slider of the YouTube Music page through the local pipe `KitsuMusic` of the Kitsu Music bot (GET / SET n only). The row under the music buttons shows only when the pipe answers; `--preview <folder> --volume` renders it.
- `DiscordMic.cs`: the user's own Discord microphone mute, read and toggled through Discord's documented local RPC (pipe `discord-ipc-N`, scopes `rpc`, `rpc.voice.read`, `rpc.voice.write`). Off unless `DiscordAppId` is set in the settings: the ID of a Discord application the user owns, with redirect `http://localhost` and "Public Client" on. No client secret (PKCE); tokens encrypted with DPAPI in `%APPDATA%\Ilot\discord.bin`. The Authorize window opens only on a click of the grey microphone. In the compact form the microphone replaces the dot and the cover. `--preview <folder> --mic | --mic-muted | --mic-link` renders it; `--discord-refresh` renews the stored tokens (exit code 0 = accepted).
- `Spring.cs`: spring animation of the island's size.
- Position (`Dock` setting, options panel): `top`, or `taskbar` = a pill over the middle of the Windows taskbar that opens upward. It is still a topmost window: nothing is injected into the taskbar; a 250 ms timer puts it back over the taskbar. It sits at the screen's center, so it suits left-aligned taskbar icons. `--preview <folder> --taskbar` renders that position.

## Design rules
- Time, date, CPU, RAM, VRAM first. Music stays small, no animation.
- Seconds only when open. No week number or day of year.
- Default accent cyan `#4FD1FF` on black. Never steal focus from the active window.
- Ilot never runs as admin; only IlotFans does. Safety limits stay hard-coded in the service.
- UI text in English; dates and numbers follow the Windows culture.
