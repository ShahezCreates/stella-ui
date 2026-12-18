STELLA UI LITE  -  a light top bar, dock, app drawer and control center for Windows 10/11
=========================================================================================

HOW TO START
1. Unzip this folder anywhere (for example D:\Windows CodeBase\StellaUI).
2. Double-click StellaUI.exe. Windows may say "Windows protected your PC" because
   the app isn't signed: click "More info", then "Run anyway".
3. A "Stella UI" star icon appears on your desktop. Double-click it to turn
   Stella UI off, and again to turn it on.

WHAT'S DIFFERENT IN LITE
Everything is drawn with plain Windows drawing. There is no built-in web browser
and no animated wallpaper, and nothing redraws unless it changes, the same way
light tools like Rainmeter work. Wallpapers are still pictures set the normal
Windows way, so they cost nothing while you work.

WHAT YOU GET
- Automatic look: colours come from your wallpaper, and everything turns light
  or dark with Windows' own app mode. Bar, dock, widgets and panels are frosted
  glass made from a softened copy of your wallpaper (no live blur, no GPU).
- Top bar: hides while an app window reaches the top of the screen. Rest the
  mouse on the top edge to bring it back. Over an app it shows close, minimise
  and maximise buttons for that app.
- Windows key: opens Stella's app drawer instead of Start. Windows-key
  shortcuts (Win+E, Win+D, Win+Shift+S...) still work. Turn it off in Stella
  Center > Settings if you want Start back.
- Stella Center (click the clock): tabs for
    Home      music, 14 switches (Wi-Fi, Bluetooth, airplane, mic, sound,
              dark mode, night light, focus, battery saver, hotspot,
              location, cast, screenshot, lock), volume and brightness,
              processor, graphics (GPU), memory and network
    AI        type a question for Stella; quick prompts; read aloud
    Clock     world clocks, a timer and a stopwatch
    Settings  Windows settings shortcuts, Stella UI themes, wallpapers and
              switches
    Volume    speakers, microphone and each app's own volume
    Browser   search the web or type an address; quick links
    Claude    start a Claude chat with your message filled in, open the app
- Dock: pinned and open apps, live window previews, smaller icons.
- Desktop widgets: clock, weather, system rings and a calendar.
- Stella, your assistant: Ctrl+Alt+S, the AI tab, or Tab in the drawer.
- Notch at the top centre: shows what's playing with bars that follow the sound.
  Point at it to open it (controls, time, weather). Double-click it for eyes
  that blink and look at your mouse. Right-click for options.
- Music mode (click the notch while music plays, or Ctrl+Alt+M): full screen,
  the desktop disappears, the screen edges glow in the album's colours and
  pulse with the beat, and synced lyrics appear word by word (lyrics from
  lrclib.net when the song has them). Works with Spotify desktop and any
  player Windows' media controls see. Esc hides it; the song keeps playing.
- "hello" is written on screen each time Stella UI starts (menu to turn off).

MAKE IT YOURS
Star menu > Theme: Auto (default), Midnight, Ocean, Rose, Forest, Light, Minimal.
Star menu > Theme > Edit theme file: opens theme.json in Notepad. Change it,
save, and Stella UI updates straight away. You can set:
  Accent, Text, Panel, Bar, Dock      colours, like "#8B6CFF" (or "#C0RRGGBB",
                                      where the first two digits set how solid)
  Font, FontSize, Corner              type and roundness
  BarHeight, BarLeft, BarCenter,      what sits where on the top bar. Pieces:
  BarRight                            "logo", "app", "island", "weather",
                                      "battery", "clock"
  ClockFormat                         for example "HH:mm" or "ddd d MMM  h:mm tt"
  DockIcon, DockMagnify,              dock icon size, the grow effect, how big
  DockMagnifyTo, DockLabels           icons grow, and name labels
  Widget, WidgetCorner                desktop clock on/off and which corner
  Animations                          false = no motion at all (lightest)
  Auto                                true = colours from the wallpaper and
                                      Windows' light/dark mode
  Glass                               false = plain tinted panels
If the file has a mistake, Stella UI keeps the last look that worked.
Star menu > Wallpaper: Frozen glass, Aurora lake, Snowy night, Mountain day, or
your own wallpaper back.

QUITTING
Double-click the desktop icon, or star menu > Turn off Stella UI. Your normal
taskbar comes back.

NOTES
- Weather comes from Open-Meteo.com (free, no account). Your approximate
  location is looked up from your internet address unless you set a city.
- Settings and theme live in %LOCALAPPDATA%\StellaUI
- Stella UI restyles Windows' own parts. It can't redraw the inside of other
  apps or replace their own title-bar buttons; the dark mode switch is the
  closest Windows allows. Window animations are Windows' own (Stella UI
  switches them on if they were off).
