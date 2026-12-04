# TODO

## Lower the frame rate on battery

On battery, Windows runs the CPU at a low clock (around 1.3 GHz). The same drawing work then takes about 17–24% of one core, compared with about 11% on AC. That's when the app's own power use matters most.

- The frame rate is chosen in `UpdateFrameRate()` in `MainWindow.xaml.cs`. On battery it uses `BatteryFrameInterval` (3 × 15.625 ms ticks, about 18 fps measured) when focused and `BackgroundFrameInterval` (5 ticks, about 11 fps) in the background. Try about 16 fps focused (4 ticks) and 8 fps in the background (8 ticks) on battery. Plugged in it's 30 or 60 fps and stays as it is. The Ctrl+Shift+D debug overlay shows the real fps and CPU use, so measure with that.
- Optionally, add a setting to choose the battery frame rate.
- Re-measure the app's CPU use on battery before and after the change.
