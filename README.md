# Stella UI

A light, glassy makeover for Windows 10 and 11: a notch at the top, a dock, an app drawer, Stella Center (quick settings, Wi-Fi and Bluetooth lists, running apps, clock, volume), desktop widgets and a full-screen music mode with lyrics. It uses almost no CPU and no GPU.

## ⬇️ Download

**[Download StellaUI.exe](https://github.com/ShahezCreates/stella-ui/raw/dist/StellaUI.exe)** (about 75 MB, nothing to install)

1. Download the file and put it anywhere you like (for example a `Stella UI` folder in Documents).
2. Double-click **StellaUI.exe**.
3. Windows may say *"Windows protected your PC"* because the app isn't signed. Click **More info**, then **Run anyway**. This only happens the first time.

That's it. A **Stella UI** icon appears on your desktop: double-click it to turn Stella UI off, and again to turn it back on.

## Updating

Stella UI checks for a new version once a day and shows a note when one is ready. Click the note, or right-click the notch and choose **Check for updates**. It downloads the new version and restarts by itself.

## Using it

| What | How |
| --- | --- |
| Stella menu (themes, wallpapers, settings) | Right-click the notch |
| Stella Center | Click the notch, or hover it and pick a tab |
| All apps and search | Press the Windows key |
| Dock | Bottom of the screen. Hover the bottom edge when an app covers it |
| Music mode | Ctrl+Alt+M, or the ⤢ button on the notch while music plays |
| Widgets | Hold a widget for 2 seconds to move, resize, change or remove it. Add more from the Widget library |
| Close an app completely | Stella Center → Apps → End task, or right-click it in the Dock → End task |
| Start with Windows | Right-click the notch → Desktop and weather → Start Stella UI with Windows |

## Turning it off or removing it

- **Turn off:** right-click the notch → **Turn off Stella UI** (or double-click the desktop icon). The normal Windows taskbar comes back straight away.
- **Remove:** turn it off, then delete StellaUI.exe, the desktop icon, and the folder `%LOCALAPPDATA%\StellaUI` (your settings).

## Building it yourself

Needs the .NET 8 SDK. From this folder: `dotnet publish -c Release -o out`, which makes `out\StellaUI.exe`.
