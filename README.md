# Stella UI

A light, glassy makeover for Windows 10 and 11: a notch at the top, a dock, an app drawer, Stella Center (quick settings, Wi-Fi and Bluetooth lists, running apps, clock, volume), desktop widgets and a full-screen music mode with lyrics. It uses almost no CPU and no GPU.

## ⬇️ Download for Windows

**[Download StellaUI.exe](https://github.com/ShahezCreates/stella-ui/raw/dist/StellaUI.exe)** (about 75 MB, nothing to install)

1. Download the file and put it anywhere you like (for example a `Stella UI` folder in Documents).
2. Double-click **StellaUI.exe**.
3. Windows may say *"Windows protected your PC"* because the app isn't signed. Click **More info**, then **Run anyway**. This only happens the first time.

That's it. A **Stella UI** icon appears on your desktop: double-click it to turn Stella UI off, and again to turn it back on.

## ⬇️ Download for Android

**[Download StellaUI-Android.apk](https://github.com/ShahezCreates/stella-ui/raw/main/android/download/StellaUI-Android.apk)** (version 0.2.0, under 1 MB, Android 9 or newer, no root)

1. Open the link on your phone, then open the downloaded file.
2. If Android asks, allow your browser to install apps.
3. Open **Stella UI** and tap **Make this my home screen**.

To update, download it again and install it over the old one. What it does is in [the Android guide](android/README.md). The rest of this page is about the Windows app.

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
