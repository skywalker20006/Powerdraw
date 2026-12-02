# TODO

## Lower the frame rate on battery

On battery, Windows runs the CPU at a low clock (around 1.3 GHz). The same drawing work then takes about 17–24% of one core, compared with about 11% on AC. That's when the app's own power use matters most.

- When the snapshot mode is `PowerMode.Battery`, drop the frame timer in `MainWindow.xaml.cs` to 15–20 fps while focused and about 10 fps in the background. Go back to 30/15 fps on AC.
- Optionally, add a setting to choose the battery frame rate.
- Re-measure the app's CPU use on battery before and after the change.
