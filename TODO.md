# TODO

## Lower the frame rate on battery

On battery, Windows runs the CPU at a low clock (around 1.3 GHz). The same drawing work then takes about 17–24% of one core, compared with about 11% on AC. That's when the app's own power use matters most.

- When the snapshot mode is `PowerMode.Battery`, lower the frame timer in `MainWindow.xaml.cs`. It's currently about 21 fps focused (3 × 15.625 ms ticks) and about 13 fps in the background (5 ticks). On battery, use about 16 fps focused (4 ticks) and 8 fps in the background (8 ticks), then switch back on AC. The Ctrl+Shift+D debug overlay shows the real fps and CPU use, so measure with that.
- Optionally, add a setting to choose the battery frame rate.
- Re-measure the app's CPU use on battery before and after the change.
