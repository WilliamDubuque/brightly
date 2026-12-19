# Brightly

Brightly is a Windows tray app that sets your monitor's brightness, contrast and color over DDC/CI. It changes the monitor's own backlight settings, the same ones in its on-screen menu, so the picture doesn't just get dimmer in software.

## What it does

- Brightness and contrast, sent to the monitor over DDC/CI
- Red, green and blue levels
- Hue and saturation, using Windows' built-in color filter
- A night light that warms the screen on a schedule and fades in over 20 minutes
- Hotkeys: `Ctrl+Alt+Up` and `Ctrl+Alt+Down` change brightness, `Ctrl+Alt+N` turns the night light on or off
- Can start with Windows

Click the tray icon to open the panel. Right-click it for a quick menu.

## More than one monitor

With two or more monitors, the panel shows a row with "All" and a button for each monitor, named from the monitor itself and ordered left to right. "All" adjusts every monitor at once. Pick one to adjust it on its own; each monitor keeps its own brightness, contrast and color. The hotkeys raise or lower every monitor by 10% from its current level.

The night light, hue and saturation always apply to every screen. Plugging a monitor in or out is picked up automatically.

## Matching monitors

Two monitors rarely look the same, even at the same settings. Click **Calibrate** on the Color tab to line them up. Every monitor fills with the same test pattern (white, grays, pure colors, skin tones, near black). The leftmost monitor is the reference. The others each get a card with brightness, red, green and blue, and mid-tone sliders for each color; adjust them until the patterns look the same. Use the arrow keys to switch patterns, H to hide the cards, Enter to save and Esc to cancel.

Saving links the monitors. While linked, moving brightness or color under "All" changes every monitor together and keeps them matched. Click **Linked** to turn that off and see the monitors without calibration.

Red, green, blue and brightness are set in the monitor itself. The mid-tone changes are a gamma curve applied by Windows, so a game or app that sets its own curve can override them until you open the Brightly panel again. A screen without DDC/CI, like a laptop panel, can still be matched; its color is done entirely with the gamma curve.

## Requirements

Windows 10 or 11. It runs on .NET Framework 4.8, which Windows already includes.

DDC/CI has to be turned on in your monitor's on-screen menu. I've only tested it on an HP 534pm, so other monitors may behave differently.

## Install

Download `Brightly.exe` from [Releases](https://github.com/WilliamDubuque/brightly/releases) and run it.

## Building

Run `build.cmd`. It uses the C# compiler that comes with Windows, so you don't need Visual Studio.

## Settings

Settings are saved in `%APPDATA%\Brightly\settings.txt`.

## License

[MIT](LICENSE)
