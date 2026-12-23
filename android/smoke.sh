#!/usr/bin/env bash
# Installs the release build on the connected (emulated) phone, walks through every screen, and fails on a crash.
# Usage: android/smoke.sh, from the repo root, after ./gradlew assembleRelease. Screenshots go to ./screens.
set -euo pipefail
APP=com.shahezcreates.stella
TOOLS=$(ls -d "$ANDROID_HOME"/build-tools/* | sort -V | tail -1)
APK=$(ls android/app/build/outputs/apk/release/*.apk | head -1)
mkdir -p screens
keytool -genkeypair -keystore throwaway.jks -storepass throwaway -alias t -keyalg RSA -validity 30 -dname CN=Test
"$TOOLS/zipalign" -f 4 "$APK" test.apk
"$TOOLS/apksigner" sign --ks throwaway.jks --ks-pass pass:throwaway test.apk

shot() { sleep "${2:-2}"; adb exec-out screencap -p > "screens/$1.png"; echo "shot $1: $(adb shell dumpsys activity activities | grep -m1 -oE 'ResumedActivity.*' || true)"; }
size=$(adb shell wm size | grep -oE '[0-9]+x[0-9]+' | tail -1); W=${size%x*}; H=${size#*x}
swipe() { adb shell input swipe $((W * $1 / 100)) $((H * $2 / 100)) $((W * $3 / 100)) $((H * $4 / 100)) "$5"; }

# a phone that has just booted is still catching up, and changing the home app then can time out
timeout 240 adb shell am wait-for-broadcast-idle > /dev/null
adb install test.apk
adb logcat -c
for try in 1 2 3 4 5; do
  adb shell cmd role add-role-holder android.app.role.HOME $APP || true
  adb shell cmd role get-role-holders android.app.role.HOME | grep -q $APP && break
  if [ $try = 5 ]; then echo "Could not make Stella the home app."; exit 1; fi
  sleep 15
done
adb shell input keyevent HOME
shot 1-welcome 8
adb shell input tap $((W / 2)) $((H * 86 / 100))   # "Start using Stella"
shot 2-home 3
swipe 50 75 50 30 150; shot 3-honeycomb
for style in globe wave cube grid; do   # the button at the end of the search bar moves on to the next style
  adb shell input tap $((W * 90 / 100)) $((H * 10 / 100)); shot "4-$style"
done
swipe 50 80 50 40 150; shot 4-scrolled
adb shell input tap $((W / 2)) $((H * 10 / 100)); sleep 2; adb shell input text "ma"; shot 5-search
adb shell input keyevent HOME; sleep 1
swipe 50 35 50 80 150; shot 6-center
adb shell input keyevent BACK; sleep 1
swipe 50 65 50 65 1200; shot 7-settings
adb shell input keyevent HOME; sleep 1
adb shell cmd notification allow_listener $APP/$APP.MediaListener
adb shell input tap $((W / 2)) $((H * 88 / 1000)); shot 8-notch
adb root > /dev/null; sleep 3; adb wait-for-device
adb shell am start -n $APP/.MusicActivity; shot 9-music 3
adb shell input keyevent HOME; sleep 1
adb shell cmd uimode night yes; shot 10-dark 3
adb shell monkey -p $APP --pct-syskeys 0 --throttle 60 -s 7 800 > monkey.log 2>&1 || { tail -30 monkey.log; exit 1; }
adb shell dumpsys meminfo $APP | grep -E "TOTAL PSS|Graphics:" || true
adb shell dumpsys gfxinfo $APP | grep -E "Total frames|Janky|percentile" | head -8 || true
if adb logcat -d | grep -A25 -E "FATAL EXCEPTION|ANR in $APP"; then echo "The app crashed."; exit 1; fi
adb shell pidof $APP
echo "No crashes."
