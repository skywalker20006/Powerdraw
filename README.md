# ⚡ PowerDraw

A live power-flow monitor for Windows laptops. See where every watt goes: from the charger or battery, through the system, to the CPU, GPU and everything else.

![PowerDraw screenshot](docs/screenshot.png)

## What it shows

| | Source | Measured or estimated |
|---|---|---|
| **CPU power** (package, cores, integrated graphics) | Windows "Energy Meter" counters (the CPU's own RAPL energy registers) | Measured |
| **NVIDIA GPU power**, power limits, temperature, load, clocks | NVIDIA's NVML library (comes with the driver) | Measured |
| **Battery** charge/discharge watts, charge level, health, voltage | Windows battery API + WMI | Measured |
| **Total system draw on battery** | Battery discharge rate | Measured |
| **Charger output on AC** | CPU + GPU + platform + battery charging | **Estimated** |
| **Platform** (screen, SSD, RAM, fans, Wi-Fi, losses) | Learned automatically while on battery | Estimated on AC |
| **Screen** watts | Brightness + refresh rate are read; watts come from the learned platform model | Estimated |
| **Fans** watts (ASUS laptops) | Fan RPM is read from the ASUS ACPI interface, read-only; watts come from the model | Estimated |
| **USB ports** output (phones, drives…) | Connected devices are detected. On battery, watts are how much the drain rose when the device was plugged in; on AC, each device's remembered draw is used | Estimated |

Click the **?** button in the app's title bar for a diagram showing exactly where each number comes from and which ones are estimates.

It also recognises the power mode: **on battery**, **AC bypass** (battery idle at its charge limit, charger powering everything), **AC charging**, and **AC + battery assist** (load is higher than the charger can deliver).

### Why charger output is an estimate

Windows doesn't report how many watts are coming out of the charger. So when you're on battery, PowerDraw learns how much your "platform" uses (total battery drain minus CPU minus GPU). On AC it adds that back to the live CPU and GPU readings. Run on battery for a few minutes once and the estimate calibrates itself.

The platform model also learns how that power depends on screen brightness and fan speed. That's what the small SCREEN and FANS circles show. They start from typical laptop figures, marked "learning". The model separates them more precisely once it has seen your brightness and fan speeds change while on battery. Calibration pauses after a minute without keyboard or mouse input, because the screen may be dimmed or off.

## Download

Grab the latest zip from [Releases](../../releases), extract it anywhere, and run `PowerDraw.exe`. Nothing else needs installing.

- `win-x64` works on almost all Windows laptops; `win-arm64` is for Snapdragon/ARM devices.
- Windows 10 (version 2004) or newer.
- The app isn't code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Click **More info → Run anyway**.

## Works best on

- **Intel laptops**: full CPU power breakdown. On some AMD laptops Windows doesn't expose the CPU power counters, and the CPU panel says so.
- **NVIDIA GPUs**: GPU power and limits. Other GPUs aren't read yet, and the GPU panel hides itself.
- Any laptop with a battery for the battery and estimation features.

## Battery-friendly by design

- **Doesn't wake a sleeping GPU.** On hybrid-graphics laptops the discrete GPU powers off when idle. PowerDraw checks its power state through Plug and Play (which doesn't wake it) before talking to the NVIDIA driver, and backs off when the GPU goes idle so it can sleep again.
- Redraws at about 20 fps when focused, about 13 fps in the background, and stops drawing when minimized.
- Needs **no admin rights and no kernel drivers**.

## Privacy

PowerDraw makes no network connections and collects no telemetry. Its only file is its own settings, in `%LOCALAPPDATA%\PowerDraw\settings.json`.

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
dotnet build src/PowerDraw/PowerDraw.csproj -c Release
```

Self-contained publish (what the release zips contain):

```powershell
dotnet publish src/PowerDraw/PowerDraw.csproj -c Release -r win-x64 -p:Platform=x64 -o publish/win-x64
```

Releases are built by GitHub Actions: push a tag like `v0.1.0` and the zips are attached to a new GitHub Release.

### Project layout

```
src/PowerDraw/
  Sensors/      CPU (PDH counters), NVIDIA (NVML), battery, device power state, polling hub
  Model/        Snapshot types, platform-power estimator, settings
  Rendering/    Win2D power-flow diagram and history chart
  ViewModels/   Readout panels
```

Built with WinUI 3 (Windows App SDK, self-contained) and Win2D.

## License

[MIT](LICENSE). PowerDraw is not affiliated with ASUS, NVIDIA, Intel or Microsoft.
