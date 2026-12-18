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

## Requirements

Windows 10 or 11. It runs on .NET Framework 4.8, which Windows already includes.

DDC/CI has to be turned on in your monitor's on-screen menu. I've only tested it on an HP 534pm, so other monitors may behave differently.

## Install

Download `Brightly.exe` from [Releases](https://github.com/WilliamDubuque/brightly/releases) and run it.

## Building

Run `build.cmd`. It uses the C# compiler that comes with Windows, so you don't need Visual Studio.

The icon is drawn by `MakeIcon.cs`. To regenerate `Brightly.ico`:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /r:System.Drawing.dll MakeIcon.cs
MakeIcon.exe Brightly.ico preview.png
```

## Settings

Settings are saved in `%APPDATA%\Brightly\settings.txt`.

## License

[MIT](LICENSE)
