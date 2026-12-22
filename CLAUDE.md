# Ilot

A Dynamic Island–style notch for Windows, at the top of the screen. WPF, .NET 9, C#.

## Build and run
- `dotnet build -c Release` (the local `nuget.config` points at nuget.org).
- Output: `bin\Release\net9.0-windows10.0.19041.0\Ilot.exe`. Single instance (mutex): close Ilot before rebuilding in place, or build with `-o` elsewhere.
- `Ilot.exe --preview <folder>` saves a PNG of every state (compact, volume, medium, apps, fans, large, pulse, options) in purple with sample apps, fans and music, without touching the mouse (`--live-media`: real current track). README images in `docs/` come from it. Use it to check any visual change.

## Files
- `MainWindow.xaml(.cs)`: the island (compact / volume HUD / hourly pulse / medium with 3 pages: gauges, apps, fans; large = all three on one screen, button top-right) and the right-click options panel.
- `Processes.cs`: per-app CPU / RAM / VRAM grouped by name, sampled only while visible.
- `Settings.cs`: settings in `%APPDATA%\Ilot\settings.json` (reads and migrates the old `reglages.json` and its French values).
- `Native.cs`: Windows calls (passive window, fullscreen, CPU, RAM, VRAM via PDH `GPU Adapter Memory` and per-process `GPU Process Memory \ Local Usage`).
- `FanClient.cs`: talks to the `IlotFans` service over the local pipe `IlotFans` (GET / SET n / AUTO only).
- `IlotFans/`: Windows service (LocalSystem) reading and setting fans via LibreHardwareMonitorLib 0.9.6 + PawnIO. 25 % floor, 100 % above 85 °C, back to BIOS after 20 s without Ilot. Only Super I/O headers follow the slider; GPU stays auto. Installed to `C:\Program Files\Ilot\IlotFans`. Update: `dotnet publish IlotFans -c Release -o IlotFans\publish` then `IlotFans\install.ps1` as admin.
- `Spring.cs`: spring animation of the island's size.

## Design rules
- Time, date, CPU, RAM, VRAM first. Music stays small, no animation.
- Seconds only when open. No week number or day of year.
- Default accent cyan `#4FD1FF` on black. Never steal focus from the active window.
- Ilot never runs as admin; only IlotFans does. Safety limits stay hard-coded in the service.
- UI text in English; dates and numbers follow the Windows culture.
