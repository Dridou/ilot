# Ilot

**A Dynamic Island–style notch for Windows.** Time, date, CPU, RAM and VRAM at a glance, at the top of your screen. Hover to open, it never steals focus.

> 🤖 **Built with AI, supervised by a human.** The code is written with [Claude Code](https://claude.com/claude-code); the design, decisions and supervision are mine, as an AI architect.

![Large layout](docs/large.png)

## Features

- **Compact bar**: time plus CPU / RAM / VRAM, always visible.
- **Three sizes**: compact bar → medium (3 pages, scroll or click the dots) → large (everything on one screen, button in the top-right corner).
- **Gauges**: CPU, RAM and dedicated VRAM, red when they run hot.
- **Apps page**: top 5 programs grouped by name, with CPU, RAM and VRAM each. Sort by any of the three.
- **Fans page** (optional): live fan speeds and temperatures, plus a 0–100 % slider for motherboard fans.
- **Hourly pulse**: on the hour, the island grows and shows the time, or just glows. You can turn it off.
- **Media**: current track with previous / play-pause / next, and a volume HUD when you change the volume.
- **Right-click options**: open on hover, click or always; accent color; size; hide in fullscreen; start with Windows.
- Lightweight: process stats are only sampled while you can see them.

| Compact | Medium | Apps |
|---|---|---|
| ![Compact](docs/compact.png) | ![Medium](docs/medium.png) | ![Apps](docs/apps.png) |

| Fans | Hourly pulse | Options |
|---|---|---|
| ![Fans](docs/fans.png) | ![Pulse](docs/pulse.png) | ![Options](docs/options.png) |

## Requirements

- Windows 10 (19041+) or Windows 11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) to build

## Build and run

```powershell
git clone https://github.com/Dridou/ilot.git
cd ilot
dotnet build -c Release
.\bin\Release\net9.0-windows10.0.19041.0\Ilot.exe
```

Right-click the island for options. Ilot also adds a tray icon (show / hide, options, quit).
Only one copy runs at a time. Settings live in `%APPDATA%\Ilot\settings.json`.

`Ilot.exe --preview <folder>` saves a PNG of each state (handy when you change the UI). Preview mode uses sample apps, fans and music, not your real ones. Add `--live-media` to show the track that is really playing.

## Fan control (optional)

Ilot itself **never runs as administrator**. Reading and setting fan speeds needs low-level hardware access, so it lives in a tiny separate Windows service, **IlotFans**:

- It is built on [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) and needs the [PawnIO](https://pawnio.eu/) driver installed (FanControl, for example, already installs it).
- It accepts only three commands (`GET`, `SET n`, `AUTO`) over a local named pipe that only the installing Windows account can open. Network access to the pipe is denied.
- Safety limits are fixed in the service, not settable through the pipe: **25 % minimum**, **100 % above 85 °C** (until 78 °C), and the fans go **back to the BIOS** 20 s after Ilot stops talking, or when the service stops.
- Only motherboard (Super I/O) fan headers follow the slider. GPU fans stay automatic.

Install (from an **administrator** PowerShell, in the repo folder):

```powershell
dotnet publish IlotFans -c Release -o IlotFans\publish
.\IlotFans\install.ps1
```

The service is copied to `C:\Program Files\Ilot\IlotFans` (only admins can modify it). To remove it: `.\IlotFans\uninstall.ps1`.

> Fan control talks to your motherboard directly. It is provided as is: check that your fans really respond and keep an eye on temperatures the first time.

## Project layout

| File | What it does |
|---|---|
| `MainWindow.xaml(.cs)` | The island: compact bar, volume HUD, hourly pulse, medium and large layouts, options panel |
| `Native.cs` | Windows calls: passive (no-focus) window, fullscreen detection, CPU, RAM, VRAM (PDH counters) |
| `Processes.cs` | Per-app CPU / RAM / VRAM, grouped by name |
| `FanClient.cs` | Talks to the IlotFans service |
| `Settings.cs` | Settings load / save |
| `Spring.cs` | Spring animation for the island's size |
| `IlotFans/` | The optional fan service and its install scripts |

## Contributing

Issues and pull requests are welcome. Keep it light: no focus stealing, no admin rights in Ilot itself, nothing sampled when it isn't on screen.

If you like Ilot, a ⭐ on the repo helps a lot.

## License

[MIT](LICENSE)
