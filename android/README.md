# Stella UI for Android

A home screen app that brings Stella UI to phones running Android 9 or newer. No root needed.

**[Download StellaUI-Android.apk](https://github.com/ShahezCreates/stella-ui/raw/main/android/download/StellaUI-Android.apk)**

| What | How |
| --- | --- |
| All apps and search | Swipe up |
| Stella Center (quick controls, volume, brightness) | Swipe down, or hold the notch |
| Player or full weather | Tap the notch |
| Music mode with lyrics and edge glow | Tap the notch while a song plays, then the note button |
| Drawer style, colours and settings | Hold an empty part of the screen |
| Dock | Hold any app to add, move or remove it |

Your own wallpaper shows behind everything, and Stella takes its colours from it.

## App drawer styles

The button at the end of the search bar moves on to the next style. All of them are in the settings too.

| Style | What it does |
| --- | --- |
| Honeycomb | Apps burst out from the middle. Drag in any direction; they grow as they near the middle |
| Globe | Apps on a globe that turns by itself. Spin it with a finger |
| Wave list | Apps in a curved list. Slide along the letters on the right edge and they swell out |
| Cube | Pages on the sides of a cube. Swipe sideways to turn it |
| Grid | The familiar grid, with rows that spring up |

## What it can't do

Android doesn't let an app restyle other apps, animate their windows, or replace the system's own quick settings and notification shade.
Wi-Fi, Bluetooth, airplane mode and dark mode tiles open Android's own switch, because apps may no longer flip those themselves.

## Permissions

Nothing is asked for up front. Each of these is optional:

- **Notification access** shows the playing song in the notch. Android offers no other way to see it. Stella doesn't read notifications.
- **Change system settings** is for the brightness slider and the rotation tile.
- **Microphone** is Android's name for hearing the phone's own sound. It is only used by "Glow follows sound" in music mode.

What leaves the phone: a rough location worked out from the internet address (geojs.io) or the city you type goes to Open-Meteo for the weather, and in music mode the song's title and artist go to LRCLIB for the lyrics.

## Building

Needs JDK 17 or newer and the Android SDK. `./gradlew assembleRelease` makes `app/build/outputs/apk/release/`.
To sign it, put a `keystore.properties` next to this file (see `app/build.gradle.kts`). Updates only install over a version signed with the same key.
The signed build that people download is `download/StellaUI-Android.apk`; replace it with each new version.
`smoke.sh` walks through every screen on an emulated phone; GitHub Actions runs it on each change here.
