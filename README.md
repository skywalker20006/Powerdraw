<div align="center">

# ⚡ PowerDraw

**See exactly where every watt goes.**

A live, animated power-flow monitor for Windows laptops: from the charger or battery, through the system, to the CPU, GPU, screen, fans and USB ports.

[![Download](https://img.shields.io/badge/download-latest%20release-38E8FF?style=for-the-badge&logo=github&logoColor=white)](../../releases/latest)

![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0A1220?style=flat-square&logo=windows&logoColor=38E8FF)
![.NET 10](https://img.shields.io/badge/.NET-10-0A1220?style=flat-square&logo=dotnet&logoColor=9D7BFF)
![WinUI 3](https://img.shields.io/badge/WinUI%203-Win2D-0A1220?style=flat-square)
![No admin needed](https://img.shields.io/badge/admin%20rights-not%20needed-0A1220?style=flat-square)
![License: MIT](https://img.shields.io/badge/license-MIT-0A1220?style=flat-square)

![PowerDraw: plugged in and charging, with power flowing from the charger to the battery, CPU, GPU, screen, fans and a phone](docs/screenshots/hero.png)

</div>

## ✨ Features

- **Live power flow:** the charger and battery feed a central SYSTEM core, which feeds the CPU, GPU, platform and USB ports. Glowing particles show the direction of power, and lightning crackles harder as the watts climb.
- **Four views,** switched from the title bar:
  - **Power Flow:** the animated orb diagram.
  - **Rig:** inside a gaming desktop, through its glass side panel. Energy flows along the real power cables from the PSU to the GPU, CPU and motherboard, and the fans spin with load.
  - **X-Ray:** inside a gaming laptop, from above. Power runs from the charger and battery to the CPU, GPU, screen and fans, and the heat pipes glow with load.
  - **Simple:** the total and a bar per part. The lightest view, at about half the CPU of the others.
- **CPU power:** package, cores, integrated graphics and uncore, plus load and effective clock speed.
- **GPU power** (NVIDIA and AMD Radeon): board power, temperature, load and clocks, plus power limits on NVIDIA.
- **Battery:** charge and discharge watts, charge level, health compared with design capacity, voltage and time left.
- **Charger output and headroom:** how much of your charger's rating you're actually using, e.g. "131 W of 240 W, 109 W spare".
- **Power modes:** detects *on battery*, *AC bypass* (battery idle at its charge limit), *AC charging* and *AC + battery assist* (the load is higher than the charger can supply).
- **Platform breakdown:** separate SCREEN and FANS circles (fan speeds on ASUS laptops), with everything else shown as OTHER.
- **USB ports:** notices when a phone or other USB device is drawing power from the laptop.
- **5-minute history chart** for system, charger, CPU, GPU and battery power.
- **Session recording:** press ⏺ in the title bar, go and play a game, then press it again for a full **session report**: energy used, average and peak draw, power over time, where the energy went, time on battery vs charger, CPU/GPU load, clocks and temperatures, plus a few fun facts. It keeps recording in the background or minimized. Every recording is also saved as a CSV (one row a second, like HWiNFO's logging), and the report can be saved as an image to share. Past recordings are listed in Settings, where you can give each one a name.
- **About my device:** Settings shows your PC at a glance: model, CPU, graphics, RAM, storage and battery health. A **hardware report** button saves what your laptop can and can't measure, for sending with feedback.
- **Live watts in the taskbar:** an optional icon next to the clock shows the total watts, even while PowerDraw is minimized (cyan on the charger, orange on battery). Hover for CPU, GPU and battery details; click to open PowerDraw. Turn it on in Settings.
- **Welcome guide:** a short tour the first time you open PowerDraw, explaining the diagram, what's measured vs estimated, recording, and where to find things. Reopen it any time from Settings.
- **Built-in explanation:** the **?** button shows exactly how every number is measured, and which ones are estimates.

## 📸 Screenshots

<table>
  <tr>
    <td width="62%"><img src="docs/screenshots/core.png" alt="Charger and battery feeding the SYSTEM core, with a phone on the USB ports"></td>
    <td width="38%"><img src="docs/screenshots/loads.png" alt="CPU, GPU and platform circles, with screen and fans branching off the platform"></td>
  </tr>
  <tr>
    <td><sub><b>The core.</b> The charger is delivering 131 W: 76 W into the battery and the rest to the system and a phone.</sub></td>
    <td><sub><b>The loads.</b> CPU, GPU and platform, with the platform split into screen and fans.</sub></td>
  </tr>
</table>

<table>
  <tr>
    <td width="30%"><img src="docs/screenshots/panels.png" alt="Readout panels for power source, battery, CPU and GPU"></td>
    <td width="70%">
      <img src="docs/screenshots/help-sources.png" alt="Help page: where each number comes from, measured or estimated">
      <br><br>
      <img src="docs/screenshots/help-totals.png" alt="Help page: how totals are worked out on battery and on AC">
    </td>
  </tr>
  <tr>
    <td><sub><b>Readouts.</b> Every number, in detail.</sub></td>
    <td><sub><b>How it measures.</b> The in-app help page shows where each number comes from and how the totals are worked out.</sub></td>
  </tr>
</table>

## 🔬 How it measures

Some numbers come straight from the hardware; others have to be worked out. PowerDraw is upfront about which is which, and estimated numbers are marked **est.** in the app.

| | Where it comes from | |
|---|---|---|
| **CPU** watts | The CPU's own energy counters (Intel RAPL), via Windows | Measured |
| **GPU** watts | The graphics driver's own library: NVIDIA (NVML) or AMD (ADL) | Measured |
| **Battery** watts, health, voltage | Windows battery API | Measured |
| **Total draw on battery** | The battery's discharge rate | Measured |
| **Charger output on AC** | CPU + GPU + platform + USB ports + battery charging | Estimated |
| **Total draw on a desktop** | A smart power supply's own output reading (Corsair HXi/RMi, NZXT E-series) | Measured |
| **Power from the wall** (desktop) | The power supply's output and its maker's efficiency curve | Estimated |
| **Screen, fans, other** | A model learned while on battery, using brightness and fan speed | Estimated |
| **USB ports** | How much the drain rose when a device was plugged in | Estimated |

**Why is the charger an estimate?** Windows has no way to read how many watts the charger is delivering. But on battery, the battery's drain *is* the true total. So PowerDraw learns what everything except the CPU and GPU uses, and adds that back on AC. Run on battery for a few minutes and it calibrates itself to your laptop.

**On a desktop?** There's no battery, so PowerDraw reads the total from a **smart power supply** instead: Corsair HXi/RMi and NZXT E-series PSUs measure their own output and report it over USB. Then the total, CPU, GPU and "rest of the PC" are all measured. Only the power taken from the wall is estimated (from the maker's efficiency curve), because these PSUs don't measure it. PowerDraw only *reads* the PSU, the same way Corsair iCUE, HWiNFO and LibreHardwareMonitor do, and never changes its fan or protection settings. Without a smart PSU, CPU and GPU are still measured, but the rest of the PC is a rough estimate.

## ⬇️ Download

**Installer (recommended)**

1. From [**Releases**](../../releases/latest), download **`PowerDraw-x.y.z-Setup-x64.exe`** (or `Setup-arm64` for Snapdragon/ARM laptops).
2. Run it and click **Install**. PowerDraw is added to the **Start menu** (and the desktop, if you leave that box ticked), and can be uninstalled from **Settings → Apps**.

It installs just for you: no admin rights needed, and no .NET or other runtimes. To update, run the newer installer. Your settings and recordings are kept, and uninstalling keeps them too (they're in `%LOCALAPPDATA%\PowerDraw`).

**Portable zip**

Prefer nothing installed? Download the `win-x64` (or `win-arm64`) zip instead, extract it anywhere and run **`PowerDraw.exe`**.

> [!NOTE]
> PowerDraw isn't code-signed yet, so Windows SmartScreen may say *"Windows protected your PC"* for the installer or the app. Click **More info → Run anyway**.

**Requirements:** Windows 10 (version 2004) or Windows 11.

## 💻 Compatibility

PowerDraw shows what your laptop can report, and any circle whose sensor isn't available simply hides itself.

| Feature | Works on |
|---|---|
| CPU power | Measured on most Intel laptops; **estimated** where the CPU doesn't report it (many AMD laptops) |
| GPU power, temperature, load | NVIDIA GPUs; AMD Radeon cards (new, not yet tested on real hardware) |
| Battery, charger estimate, screen, USB ports | Any Windows laptop with a battery |
| Fan speeds (FANS circle) | ASUS laptops |
| Measured total on a desktop | Corsair HX750i/850i/1000i/1200i/1500i, RM650i/750i/850i/1000i; NZXT E500/E650/E850 (new, not yet tested on real hardware) |

Don't want a circle? The SCREEN, FANS and USB PORTS circles can each be hidden in **Settings → Show in diagram**. Their watts still count towards the totals.

## 🧪 Tested on / Known limitations

**Tested on:** so far, only one laptop:

| Laptop | CPU | GPU | Charger | Windows |
|---|---|---|---|---|
| ASUS TUF F15 | Intel Core i7-13620H | NVIDIA RTX 4070 Laptop GPU | 240 W | Windows 11 |

Everything else in the Compatibility table is what *should* work based on the Windows APIs used, not what has been tried. If you run it on another laptop or a desktop, I'd love to hear how it went, good or bad. **Settings → Hardware report** saves a list of what your PC can and can't measure (no personal details). Please send it along, as it's what tells me how to support your hardware. The **?** page also shows this under *On this PC*.

**Known limitations:**

- **The charger reading on AC is an estimate.** Windows can't read charger watts, so PowerDraw adds up the parts and a platform figure it learns on battery. Until it has run on battery for a few minutes, that figure is a generic guess.
- **The charger rating isn't detected.** It defaults to 240 W; set your own in Settings so the "spare" figure is right.
- **USB ports watts are a rough estimate.** They come from how much the battery drain rose when a device was plugged in, so they're only really measured on battery. Charge-only gadgets such as power banks don't identify themselves to Windows and aren't shown at all.
- **Screen and fan watts are estimates** from a model learned on battery, based on brightness and fan speed. The screen is the built-in panel only; external monitors aren't counted.
- **AMD Radeon support is new and untested.** It uses AMD's own driver library, but hasn't been tried on a real Radeon laptop yet. If you have one, a hardware report (Settings) would really help. Intel Arc cards show no GPU circle yet, and power limits are only shown for NVIDIA.
- **CPU power comes from Windows' energy counters,** which most Intel laptops have but many AMD laptops don't. Without them, PowerDraw estimates CPU watts from CPU load and clock speed, learned while on battery, and marks them **est.** The estimate is rougher, and needs some time on battery (busy and idle) to learn.
- **Fan speeds are ASUS only.**
- **Not code-signed,** so SmartScreen warns on first run.
- **English only.**

If PowerDraw crashes, it saves a short report to `%LOCALAPPDATA%\PowerDraw\crash-<date>.txt` and tells you where it is. Please send that file along with any bug report. It contains the error, the app and Windows versions, and your laptop model and CPU, nothing personal.

## 🔋 Light on your battery

- **Never wakes a sleeping GPU.** On hybrid-graphics laptops the graphics card (NVIDIA or AMD) powers off when idle. PowerDraw checks its power state first, and only reads it while it's already awake.
- **Low-key animation:** 30 fps when plugged in (or on a desktop), or 60 fps with **Smooth animation** on in Settings. About 18 fps on battery, about 11 fps in the background, and nothing at all when minimized. Measured on an i7-13620H, PowerDraw uses under 1 % of the CPU at 30 fps and about 1.4 % at 60 fps.
- **No admin rights, no drivers, no internet.** PowerDraw installs nothing, never connects anywhere and collects no telemetry. Everything it saves stays in `%LOCALAPPDATA%\PowerDraw`: `settings.json`, your recordings (in `Recordings`), and a crash report if it ever crashes.

## 🥚 One more thing

Have fun hunting for the easter eggs hidden around the app… and there's a secret debug mode too. 😉

## 🛠️ Building from source

Requires Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build src/PowerDraw/PowerDraw.csproj -c Release
```

To produce a self-contained build like the release zips:

```powershell
dotnet publish src/PowerDraw/PowerDraw.csproj -c Release -r win-x64 -p:Platform=x64 -o publish/win-x64
```

Releases are built by GitHub Actions: pushing a tag like `v0.1.0` builds the x64 and ARM64 zips and installers and attaches them to a GitHub Release, with notes from that version's section of `CHANGELOG.md`. The installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php) from `installer/PowerDraw.iss`.

<details>
<summary>Project layout</summary>

```
src/PowerDraw/
  Sensors/      CPU (Windows performance counters), NVIDIA (NVML), AMD (ADL), battery, screen,
                ASUS fans, USB devices, GPU power state
  Model/        Snapshot types, power estimator, learned platform model, USB ports estimator, settings,
                session recorder (CSV) and session statistics
  Rendering/    Win2D power-flow diagram, history chart, colour palette
  ViewModels/   Readout panels
  Views/        "How PowerDraw measures" help page, session report
  Fun/          …you'll see
```

Built with WinUI 3 (Windows App SDK, self-contained) and Win2D.
</details>

## 🗺️ Roadmap

- Lower frame rate automatically on battery, to save even more power
- Automatic updates (there's an installer now; updates still mean running the newer one)
- Code signing, so SmartScreen stops complaining
- GPU power for Intel Arc graphics
- Fan speeds on more laptop brands
- More smart power supplies (e.g. Corsair AXi, ASUS ROG Thor)

## 📄 License

[MIT](LICENSE)

PowerDraw is an independent project and is not affiliated with or endorsed by ASUS, NVIDIA, AMD, Intel or Microsoft.
