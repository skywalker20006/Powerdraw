# Changelog

Each release's notes on GitHub come from its section below.

## v0.2.0 (2026-12-03)

### ✨ New

- **🔴 Session recording.** Press the new record button (next to **?** in the title bar), go and play a game, then press it again to get a full **session report**:
  - Energy used, average draw, peak draw, and the highest 30-second average: what a game really pulls.
  - **Power over time** for the whole session (system, CPU and GPU), with a strip showing when you were on battery, on the charger, charging, or had the battery helping.
  - **Where the energy went:** CPU, GPU, screen, fans, other parts and USB devices.
  - **Power source:** time in each mode, peak charger load, how often the charger was at its limit, and battery use.
  - CPU and GPU load, clock speeds and GPU temperature, fan speed and screen brightness.
  - A few fun facts, like how many phone charges' worth of energy you used.
  - **Save as image** to share the report, and **Open CSV** for the raw data.
  - It keeps recording while PowerDraw is in the background or minimized.
  - Every recording is saved as a CSV (one row a second, like HWiNFO's logging), and Excel opens it.
  - Past recordings are listed in **Settings**, so you can open their reports again.
- **🧯 Crash reports.** If PowerDraw crashes, it saves a short report and tells you where it is, so you can send it to the developer. The report holds the error, the app and Windows versions, and your laptop model and CPU: nothing personal. **Settings → Crash reports** lists them and opens the folder for you.
- **👁️ Hide circles.** **Settings → Show in diagram** can hide the SCREEN, FANS and USB PORTS circles, which are estimates. Their watts still count towards the totals.

### 🛠️ Improved

- The history chart now shows its units: **W** on the scale and in the legend, a time axis from *5 min ago* to *now*, and a "Watts · last 5 minutes" caption.
- Errors inside timers and screen updates are now caught and reported. Before, they could close the app without leaving any trace.

### 📄 Docs

- The README has a new **Tested on / Known limitations** section.

## v0.1.1 (2026-12-03)

- USB PORTS readings are more reliable, and phones show their real names.

## v0.1.0 (2026-12-02)

First release.

- Live, animated power flow from the charger and battery, through the SYSTEM core, to the CPU, GPU, platform, screen, fans and USB ports.
- CPU power (Intel RAPL), NVIDIA GPU power, battery charge and discharge, a charger output estimate and headroom, and power modes.
- A 5-minute history chart, a "How PowerDraw measures" help page, and a few hidden easter eggs.
