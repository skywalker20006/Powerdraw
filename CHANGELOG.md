# Changelog

Each release's notes on GitHub come from its section below.

## v0.8.3 (2026-12-22)

### ✨ New

- **✨ A loading state for Power Flow.** For the second or two after PowerDraw opens, before the first reading arrives, each circle shows a glowing placeholder in its colour with a shimmer sweeping across the diagram, and the core reads *READING SENSORS*. The real numbers then fade in. It used to show 0.0 W everywhere until then.
- **❓ What's "Rest of the PC"?** In Simple view, hover the **?** next to it for an explanation: memory, the SSD, Wi-Fi, speakers, the motherboard and power lost in conversion, worked out as what's left of the total.

### 🐞 Fixed

- In Simple view, the battery's value (e.g. *61 % · supplying 7.8 W*) was too wide for its column and its first characters were cut off. The column is wider now.

## v0.8.2 (2026-12-22)

### 🛠️ Improved

- **PowerDraw remembers its window.** It reopens at the size and position you left it, and maximized if it was. If that spot is no longer on a screen (say the monitor it was on is unplugged), it opens centred instead.
- **Neater MEASURED / ESTIMATED badges** in *How PowerDraw measures*: the label is now centred in the badge, where it used to sit slightly high.

## v0.8.1 (2026-12-22)

### ✨ New

- **✏️ Name your recordings.** In **Settings → Reports**, click the pencil next to a recording to give it a name, like *Elden Ring boss fight*. Press Enter to save or Esc to cancel, and leave it empty to go back to just the date. The name shows in the list, at the top of the session report (so a saved report image says what the session was), and in the file name, so you can find it in File Explorer too, e.g. `PowerDraw-2026-12-05-153000 - Elden Ring boss fight.csv`. A report image saved from it is renamed along with it.

### 🐞 Fixed

- **On battery, PowerDraw no longer keeps waking a sleeping NVIDIA graphics card.** With *Don't wake a sleeping graphics card* on (the default), the card should stay powered off, but it was being woken about every 2 seconds and was awake most of the time while PowerDraw was open. On an RTX 4070 laptop that raised the whole laptop's draw from about 9 W to over 30 W. Now the card stays asleep, and PowerDraw only reads it once something else, such as a game, has kept it awake for a few seconds. The same wait applies to AMD Radeon cards.

## v0.8.0 (2026-12-05)

### ✨ New

- **🖼️ Four views.** A new view button in the title bar switches the main picture:
  - **Power Flow:** the orb diagram you know.
  - **Rig:** a gaming desktop seen through its glass side panel. Energy flows along the real power cables (PSU to the GPU, CPU and motherboard, plus the cord from the wall), parts glow brighter as they draw more, the GPU fans stop when it's cool and spin up with load, and the RAM lighting slowly cycles.
  - **X-Ray:** the inside of a gaming laptop from above, with twin fans spinning at their real speeds, copper heat pipes that glow with load, the battery pack showing its charge, the charger plugged into the side, and the screen cable at the hinge.
  - **Simple:** the total, a one-line summary and a bar per part. It has no drawing canvas and no frame timer, and uses about half the CPU of the other views (≈ 0.35 % vs ≈ 0.7–0.8 % on an i7-13620H).

  Your choice is remembered.

- **🎞️ Smoother animation when plugged in.** The diagram now runs at **30 fps** when plugged in or on a desktop (it was about 18 fps), using almost no extra CPU. For buttery motion, turn on **Settings → Smooth animation (60 fps)**. It uses about twice the CPU, though still only around 1.4 % on an i7-13620H. On battery and in the background the animation stays at its light, battery-friendly rates, and it stops completely when minimized.
- **🔌 Set your charger in the welcome guide.** The guide now asks for your charger's wattage (or, on a desktop, your power supply's) right away, so you don't have to find it in Settings. A smart power supply fills it in by itself. You can still change it any time in Settings.

### 🛠️ Improved

- **Settings in tabs.** Settings is split into **General, Diagram, My device and Reports**, so everything fits without scrolling.
- **Taskbar watts now show the unit,** e.g. **40W**, with a smaller "W" so the number stays easy to read.

### 🐞 Fixed

- Closing PowerDraw could, rarely, show a "PowerDraw crashed" message if one last frame was drawn while the window was closing. It no longer draws once closing starts.

## v0.7.0 (2026-12-04)

### ✨ New

- **⚡ Live watts in the taskbar.** Turn on **Settings → Live watts in the taskbar** and an icon next to the clock shows your PC's total watts, updated every second, even while PowerDraw is minimized (great while gaming). It's cyan on the charger and orange on battery, and adapts to a light or dark taskbar. Hover for CPU, GPU and battery details, click to open PowerDraw, or right-click for *Open*, *Hide live watts* and *Exit*. On Windows 11, new icons start in the hidden "^" area: drag it next to the clock, or allow it under Settings → Personalization → Taskbar → Other system tray icons.

## v0.6.0 (2026-12-04)

### ✨ New

- **👋 Welcome guide.** The first time you open PowerDraw, a short six-page tour explains the power-flow diagram, what's measured and what's estimated, recording a session, the readouts and history chart, and where help and settings are. Use Next/Back (or the arrow keys), or skip it. It only appears once, and you can open it again any time from **Settings → Welcome guide**.

### 🛠️ Improved

- The charger / power supply rating in Settings now goes up to 2000 W, for big desktop power supplies.

## v0.5.0 (2026-12-04)

### ✨ New

- **🖥️ Desktop PCs with a smart power supply.** Corsair HXi/RMi and NZXT E-series power supplies measure their own output and report it over USB, and PowerDraw now reads it. On a desktop with one, the total draw, CPU, GPU and "rest of the PC" are all **measured**, not estimated. A new **POWER SUPPLY** card shows output, each rail (+12V, +5V, +3.3V), input voltage, temperature and fan, plus power from the wall and efficiency (estimated from the maker's efficiency curve, as these PSUs don't report it). PowerDraw only reads: it never changes the PSU's fan or protection settings. *New and not yet tested on a real smart PSU: if you have one, please send a hardware report.*
- **Desktop mode.** On a PC without a battery, the CHARGER circle becomes **POWER SUPPLY** (with its rating), the empty battery card is hidden, and the diagram's scale fits a desktop.

## v0.4.2 (2026-12-04)

### 🐞 Fixed

- **"Open recordings folder" (and the other folder buttons) seemed to do nothing.** The Explorer window opened behind PowerDraw. It now comes to the front, and the Settings panel closes so it isn't in the way.
- **The Settings panel had square corners.** It's back to Windows' rounded corners.
- **Phones using USB tethering showed up as "RNDIS" at 1 W.** A phone sharing its internet over USB appears to Windows as a network adapter. PowerDraw now recognises it as a phone (by its maker's USB ID, e.g. Xiaomi, Samsung, Google), shows its real name (e.g. "Redmi Note 14 Pro"), and assumes a phone's typical 5 W until it has measured it on battery.

## v0.4.1 (2026-12-03)

### ✨ New

- **📦 Installer.** Releases now include **`PowerDraw-x.y.z-Setup-x64.exe`** (and ARM64). Run it and PowerDraw appears in the Start menu (plus an optional desktop shortcut), with an uninstaller in Settings → Apps. No admin rights needed. Installing a newer version upgrades the old one, and your settings and recordings are always kept. The portable zip is still there if you prefer it.

## v0.4.0 (2026-12-03)

### ✨ New

- **🔴 AMD Radeon graphics cards.** The GPU circle now works with AMD Radeon cards too, through AMD's own driver library (ADL): power, temperature, load and clocks. Like NVIDIA, a sleeping card is never woken up. *This is new and hasn't been tested on a real Radeon laptop yet: if you have one, please send a hardware report.*
- The hardware report now lists every sensor AMD's driver offers (for Radeon cards and Ryzen chips), to help support more AMD laptops.

### 🐞 Fixed

- The session report's fun fact no longer says the battery "had to help" just because the charger peaked near its rating. It now says so only when the battery really did help, and otherwise notes that the charger kept up (and whether it was also charging the battery at the time).

## v0.3.0 (2026-12-03)

### ✨ New

- **🖥️ About my device.** Settings now shows your PC at a glance: device name and model, Windows version, processor (cores and threads), graphics (with video memory), RAM (size, type and speed), storage (drive, size and type) and battery (capacity and health).
- **🧾 Hardware report.** **Settings → Hardware report** saves a short list of what your laptop can and can't measure: graphics adapters, power counters, fan interfaces and current readings. Nothing personal is included. Testers can send it so PowerDraw can support more laptops.
- **💻 "On this laptop" on the help page.** The **?** page now shows which readings your laptop measures, which are estimated, and which aren't available, and why.
- **🧠 CPU power estimate.** On laptops whose CPU doesn't report its power (many AMD ones), PowerDraw now learns it on battery from CPU load and clock speed, and marks it **est.** This also makes the charger estimate on AC much more accurate on those laptops, since it no longer leaves the CPU out.

### 🛠️ Improved

- **Bigger Settings panel**, in three columns (display & sensors, about my device, reports & recordings), so it no longer needs scrolling.
- Missing readings now say so ("Not reported", "—") instead of showing a misleading 0 W.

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
