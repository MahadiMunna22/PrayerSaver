<h1 align="center">PrayerSaver: Open-Source Prayer Reminder for Windows</h1>

<p align="center"><b>Never miss a prayer again.</b><br/>
A free, open-source Windows screensaver that shows Islamic prayer times, a live countdown ring and a "best time to pray" reminder.</p>

<p align="center">
  <img src="./screenshots/SS1.png" width="24%" alt="PrayerSaver prayer reminder screenshot 1"/>
  <img src="./screenshots/SS2.png" width="24%" alt="PrayerSaver prayer reminder screenshot 2"/>
  <img src="./screenshots/SS3.png" width="24%" alt="PrayerSaver prayer reminder screenshot 3"/>
  <img src="./screenshots/SS4.png" width="24%" alt="PrayerSaver prayer reminder screenshot 4"/>
</p>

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
- Large clock and date, plus "best time" and window countdowns
- Current temperature and weather (conditions, feels-like, humidity, wind) from [Open-Meteo](https://open-meteo.com), free and keyless
- Prayer times for your city from the [AlAdhan API](https://aladhan.com/prayer-times-api), cached daily for offline use
- Native Windows screensaver (`.scr`) built with C# and WPF
- Free and open source, no account or tracking
- Marks forbidden prayer times at sunrise, zenith and sunset
- Reloads at midnight, so it keeps working if left running for days
- Exits on any key, click or larger mouse movement

## How it reads your day

| Prayer | Window | Green (best time) | Red (last minutes) |
|---|---|---|---|
| Fajr | Fajr to sunrise | First half | Last 20 min |
| Dhuhr | Dhuhr to Asr | First half | Last 30 min |
| Asr | Asr to sunset | Until 40 min before sunset | Last 15 min |
| Maghrib | Maghrib to Isha | First 20 min | Last 20 min |
| Isha | Isha to Islamic midnight | Until first third of the night | Last 30 min |

Orange covers the time between green and red. Between windows the ring is grey and counts down to the next prayer.

### Forbidden times

Purple marks the times when prayer is forbidden (makruh):

| Time | Default span | Shown as |
|---|---|---|
| Sunrise | 15 min after sunrise | Purple ring, "Forbidden time · do not pray" |
| Zenith (zawal) | 10 min before Dhuhr | Purple ring, then "Dhuhr starts …" |
| Sunset | 15 min before sunset | Pill inside the Asr window, "Forbidden · sunset" |

Between Fajr and Dhuhr, the grey ring shows the upcoming sunrise and zenith spans as purple segments. You can change the spans in `config.json` (see below). Set a value to `0` to hide that time. These are practical defaults, not a fatwa, and scholars differ. Adjust them in `Store.BuildWindows` (`Program.cs`), and always verify times with your local mosque.

## Get started

**Requirements:** Windows 10/11 (x64) with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

### Option A: Download

1. Get `PrayerSaver.scr` from the [Releases](../../releases) page.
2. Continue with **Install** below.

### Option B: Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows, macOS or Linux.

```bash
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
cp bin/Release/net10.0-windows/win-x64/publish/PrayerSaver.exe PrayerSaver.scr
```

On Windows, use `copy` instead of `cp`. For a build with no runtime dependency, use `--self-contained true -p:IncludeNativeLibrariesForSelfExtract=true`.

### Install

1. Copy `PrayerSaver.scr` to a permanent folder, e.g. `C:\PrayerSaver\`.
2. Test it: `.\PrayerSaver.scr /s`
3. Right-click the file and choose **Install**, or pick it in **Settings > Personalization > Lock screen > Screen saver**.
4. Set **Wait** to the idle time you want.

### Set your city

Run `PrayerSaver.scr` without arguments to open `%AppData%\PrayerSaver\config.json`:

```json
{
  "City": "Bern", "Country": "CH", "Method": 3,
  "SunriseMinutes": 15, "ZenithMinutes": 10, "SunsetMinutes": 15,
  "ShowWeather": true, "TemperatureUnit": "celsius"
}
```

`Method` is an [AlAdhan calculation method](https://aladhan.com/calculation-methods) ID (e.g. `2` ISNA, `3` MWL, `4` Umm al-Qura, `13` Diyanet). Keys are case-sensitive. The `*Minutes` keys are optional and set the forbidden-time spans. Cached days are keyed by city, country and method, and old ones are deleted automatically.

Weather updates every 15 minutes and is looked up from your `City` and `Country`. Set `TemperatureUnit` to `"fahrenheit"` for °F and mph, or `ShowWeather` to `false` to hide it. If the wrong place is found, add `"Latitude": 46.95, "Longitude": 7.45` with your own coordinates.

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
- **Nothing appears:** confirm the .NET Desktop Runtime is installed.
- **Build error `NETSDK1136`:** the target framework must end in `-windows`.

## Contributing

Issues and pull requests are welcome. Ideas: offline prayer calculation, a settings dialog, multi-monitor layout, per-prayer best-time settings in `config.json`.

## Security

`.scr` files are executables. Only install ones you built or downloaded from this repository's Releases.

## License

Released under the [MIT License](LICENSE). Add a `LICENSE` file to the repository root.

<sub>Topics: prayer-times, prayer-reminder, islamic, salah, screensaver, windows, wpf, csharp, dotnet, open-source</sub>
