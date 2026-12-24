<h1 align="center">PrayerSaver: Open-Source Prayer Reminder for Windows</h1>

<p align="center"><b>Never miss a prayer again.</b><br/>
A free, open-source Windows screensaver that shows Islamic prayer times, a live countdown ring and a "best time to pray" reminder.</p>

<p align="center">
  <img src="./screenshots/SS1.png" width="24%" alt="PrayerSaver: Dhuhr in its best time, with the remaining time and weather"/>
  <img src="./screenshots/SS2.png" width="24%" alt="PrayerSaver: The forbidden time before sunset, after Asr has ended"/>
  <img src="./screenshots/SS3.png" width="24%" alt="PrayerSaver: Countdown to the next prayer"/>
  <img src="./screenshots/SS4.png" width="24%" alt="PrayerSaver: Ramadan, with the end of sehri and iftar"/>
</p>

<p align="center"><sub>Best time · Forbidden time · Next prayer · Ramadan. Taken with the macOS/Linux version; the Windows screensaver has the same layout.</sub></p>

<p align="center">
  <a href="../../releases">Download</a> ·
  <a href="#get-started">Get started</a> ·
  <a href="#how-it-reads-your-day">Prayer windows</a> ·
  <a href="#troubleshooting">Troubleshooting</a>
</p>

## Why PrayerSaver?

Work, study and games make it easy to lose track of time. PrayerSaver uses the moment your PC goes idle as a gentle prayer reminder. It shows you:

- **Which prayer is current**, and how long its window lasts
- **How much of the best time is left**, so you know whether to pray now or soon
- **A calm colour cue**: green means plenty of time, orange means do not delay, red means the window is closing
- **What is next**, with a countdown, when you are between prayers

Walk away from your desk, come back, and you already know what to do next.

## Features

- Live progress ring with green, orange and red zones
- Large clock and date, a "best time" countdown in the ring and the remaining time at the bottom left
- At the bottom right, current temperature and weather (conditions, feels-like, humidity, wind) from [Open-Meteo](https://open-meteo.com), with [MET Norway](https://api.met.no) as an automatic backup, both free and keyless
- Prayer times for your city from the [AlAdhan API](https://aladhan.com/prayer-times-api), saved for this year and next so they work offline
- Native Windows screensaver (`.scr`) built with C# and WPF
- Free and open source, no account or tracking
- Single-file full-screen version for macOS and Linux (`PrayerSaver.html`), with a small script that opens it when the computer is idle
- Marks forbidden prayer times at sunrise, zenith and sunset
- In Ramadan, shows when sehri ends at the top left and the time of iftar at the top right
- Dimmed background photo that follows the prayer times: dawn at Fajr, then sunrise, midday, afternoon, sunset and night. The photos are built into the file, so they work offline
- Reloads at midnight, so it keeps working if left running for days
- Exits on any key, click or larger mouse movement

## How it reads your day

| Prayer | Window | Green (best time) | Red (last minutes) |
|---|---|---|---|
| Fajr | Fajr to sunrise | First half | Last 20 min |
| Dhuhr | Dhuhr to Asr | First half | Last 30 min |
| Asr | Asr to the forbidden time before sunset | Until 40 min before sunset | Last 15 min |
| Maghrib | Maghrib to Isha | First 20 min | Last 20 min |
| Isha | Isha to Islamic midnight | Until first third of the night | Last 30 min |

Orange covers the time between green and red. Between windows the ring is grey and counts down to the next prayer.

### Forbidden times

Purple marks the times when prayer is forbidden (makruh):

| Time | Default span | Shown as |
|---|---|---|
| Sunrise | 15 min after sunrise | Purple ring, "Forbidden time · do not pray" |
| Zenith (zawal) | 10 min before Dhuhr | Purple ring, then "Dhuhr starts …" |
| Sunset | 15 min before sunset | Purple ring after Asr ends, then "Maghrib starts …" |

Between Fajr and Dhuhr, the grey ring shows the upcoming sunrise and zenith spans as purple segments. You can change the spans in `config.json` (see below). Set a value to `0` to hide that time; with `SunsetMinutes` at `0`, Asr lasts until sunset. These are practical defaults, not a fatwa, and scholars differ. Adjust them in `Store.BuildWindows` (`Program.cs`) or `buildWindows` (`PrayerSaver.html`), and always verify times with your local mosque.

## Get started

**Requirements:** Windows 10/11 (x64). `PrayerSaver.scr` also needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0); `PrayerSaver-standalone.scr` has everything built in.

### Option A: Download

1. Get `PrayerSaver-standalone.scr` (or the smaller `PrayerSaver.scr`) from the [Releases](../../releases) page.
2. Continue with **Install** below.

### Option B: Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows, macOS or Linux.

```bash
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
cp bin/Release/net10.0-windows/win-x64/publish/PrayerSaver.exe PrayerSaver.scr
```

On Windows, use `copy` instead of `cp`. For a build with no runtime dependency, use `--self-contained true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true`.

### Install

1. Copy `PrayerSaver.scr` to a permanent folder, e.g. `C:\PrayerSaver\`.
2. Test it: `.\PrayerSaver.scr /s`
3. Right-click the file and choose **Install**, or pick it in **Settings > Personalization > Lock screen > Screen saver**.
4. Set **Wait** to the idle time you want.

### macOS and Linux

`PrayerSaver.html` is the same screen as a single file, with nothing to install. Open it yourself, or let `prayersaver.sh` open it when the computer is idle.

1. Download `PrayerSaver.html` and open it in an up-to-date Chrome, Edge, Firefox or Safari.
2. Click, or press `F`, for full screen. Click again or press `Esc` to leave. Your browser's own shortcut works too (`Ctrl+Cmd+F` on macOS, `F11` on Linux).
3. To set your city, open the file in a text editor and change `CONFIG` near the top of the script. The names match `config.json` below.

Opened this way, it asks the browser to keep the display awake while it is visible.

**Open automatically when idle**, like a screensaver: put `prayersaver.sh` in the same folder as `PrayerSaver.html` and run this in a terminal there, with the idle time in minutes:

```bash
sh prayersaver.sh install 5
```

It opens full screen after that time without input and closes on any key or mouse movement. It starts again each time you sign in, waits while a video or call keeps the screen on, and lets the display turn off and lock as usual.

- Run the same command again to change the minutes, or after editing `PrayerSaver.html`, because it uses its own copy.
- Go online the first time it opens, so it can save the prayer times. It keeps its own copy, separate from your browser's.
- `sh prayersaver.sh now` opens it right away, and `sh prayersaver.sh uninstall` removes it.
- On macOS it needs no browser. With several monitors, the others turn black. Set the system screen saver to **Never** or to a longer time.
- On Linux it needs Chrome, Chromium, Edge, Brave or Firefox, and works on GNOME. Other desktops need an X11 session and the `xprintidle` package. With several monitors, move the mouse on the one showing PrayerSaver to close it.
- GNOME turns the screen off after 5 minutes by default. Set **Settings → Power → Screen Blank** to a longer time than the one you install with, or it never opens. `install` warns you and prints the command to change it. The automatic lock then also starts later.
- It cannot run on the login screen, where nobody is signed in.

### Set your city (Windows)

Run `PrayerSaver.scr` without arguments to open `%AppData%\PrayerSaver\config.json`:

```json
{
  "City": "Bern", "Country": "CH", "Method": 3,
  "SunriseMinutes": 15, "ZenithMinutes": 10, "SunsetMinutes": 15,
  "ShowWeather": true, "TemperatureUnit": "celsius"
}
```

`Method` is an [AlAdhan calculation method](https://aladhan.com/calculation-methods) ID (e.g. `2` ISNA, `3` MWL, `4` Umm al-Qura, `13` Diyanet). The `*Minutes` keys are optional and set the forbidden-time spans. Prayer times are saved per year, city, country and method, and past years are deleted automatically.

Weather updates every 15 minutes and is looked up from your `City` and `Country`. Set `TemperatureUnit` to `"fahrenheit"` for °F and mph, or `ShowWeather` to `false` to hide it. If the wrong place is found, or to work in a place without internet, add `"Latitude": 46.95, "Longitude": 7.45` with your own coordinates. They replace the city for both weather and prayer times.

### Ramadan

During Ramadan, the end of sehri (Fajr) appears at the top left and iftar (Maghrib) at the top right. After iftar they switch to the next day, so they also show on the evening before the first fast. Some mosques stop sehri a few minutes before Fajr, so follow yours.

The dates follow the Umm al-Qura (Saudi) calendar. If Ramadan starts one day later where you live, set `"RamadanOffsetDays": 1`; use `-1` if it starts a day earlier.

## Offline use

After one connection, PrayerSaver saves the prayer times of your city for this year and next, and they keep working without internet.

Never online, or changed city while offline? Set `Latitude` and `Longitude` and the times are calculated on your computer until they can be downloaded. Calculated times match the downloaded ones to the minute in most places, except Asr, which can differ by up to 3 minutes (more in the far north). Method 15 (Moonsighting) falls back to method 3. Your computer must be set to the time zone of the place.

Weather needs a connection: offline, the last reading stays for up to 24 hours, marked with the time it was updated.

## Good to know

- It starts after an idle timeout on the unlocked desktop. It does not replace the lock screen and will not show after `Win + L`.
- The settings preview (`/p`) is blank, and the UI appears on the primary monitor only.

## Troubleshooting

### The screensaver never starts, or the screen goes blank

Two settings fixed this on my laptop. Check both.

**1. Make sure the screen does not turn off first**

If Windows turns the display off before the screensaver's **Wait** time, you only see a blank screen.

1. Open **Settings > System > Power & battery > Screen and sleep**.
2. Set **Screen off** to **Never** (or longer than the screensaver **Wait**) for both **On battery** and **Plugged in**.
3. Optional: in **Control Panel > Power Options > Change plan settings > Change advanced power settings**, set **Display > Turn off display after** to `0` (never) for both modes.

**2. Check what blocks idle detection**

Run this in an **admin** terminal:

```cmd
powercfg /requests
```

If a process is listed under `DISPLAY` or `SYSTEM`, Windows does not treat the PC as idle, so no screensaver starts. On my machine it was Intel's `ipf_helper.exe` (Intel Innovation Platform Framework). The service is named `ipfsvc`. You can confirm yours with:

```cmd
powershell -Command "Get-CimInstance Win32_Service | Where-Object { $_.DisplayName -like '*Innovation*' } | Select-Object Name, DisplayName, State"
```

Stop and disable it (run each command on its own line, and keep the space after `start=`):

```cmd
sc stop ipfsvc
sc config ipfsvc start= disabled
```

Then run `powercfg /requests` again. `DISPLAY` and `SYSTEM` should show `None`.

`Intel(R) Innovation Platform Framework` is the display name, which `sc` does not accept; use the service name `ipfsvc`.

> **Note:** This service may handle thermal or fan management on some laptops. Keep an eye on temperatures, and re-enable it if needed:
> ```cmd
> sc config ipfsvc start= auto
> sc start ipfsvc
> ```
> Updating the Intel Innovation Platform Framework driver from your laptop maker may fix the issue without disabling the service.

### Other issues

- **Test the screensaver on its own:** run `PrayerSaver.scr /s` in a terminal. If it works there but not from idle, the problem is in the two steps above, not in PrayerSaver. Do not lock the PC with `Win + L` while testing.
- **An old version still shows:** Windows keeps running the file you installed. Replace that copy with the new `PrayerSaver.scr`, then select it again in the screen saver settings.
- **"Weather unavailable" or "No prayer times":** check `config.json` and your connection. Prayer times are retried every 30 seconds and weather every minute.
- **Nothing appears:** confirm the .NET Desktop Runtime is installed.
- **Build error `NETSDK1136`:** the target framework must end in `-windows`.

## Contributing

Issues and pull requests are welcome. Ideas: offline prayer calculation, a settings dialog, multi-monitor layout, per-prayer best-time settings in `config.json`.

## Security

`.scr` files are executables. Only install ones you built or downloaded from this repository's Releases.

## License

Released under the [MIT License](LICENSE). Add a `LICENSE` file to the repository root.

The background photos in [wallpapers](wallpapers/) are all CC0 from PxHere, resized. Each is shown from the time in its name until the next one:

- `fajr`: [Tree in still water](https://pxhere.com/en/photo/628743)
- `sunrise`: [Minarets and red sun](https://pxhere.com/en/photo/541370)
- `dhuhr`: [Mosque in daylight](https://pxhere.com/en/photo/1620227)
- `asr`: [Minarets of the Blue Mosque, Istanbul](https://pxhere.com/en/photo/1113183)
- `maghrib`: [Mosque in Gampola, Sri Lanka](https://pxhere.com/en/photo/1111403)
- `isha`: [Sheikh Zayed Grand Mosque, Abu Dhabi](https://pxhere.com/en/photo/1436763) by Григорий Жарких

<sub>Topics: prayer-times, prayer-reminder, islamic, salah, screensaver, windows, wpf, csharp, dotnet, open-source</sub>



