# Event Scheduler

A lightweight Windows desktop event scheduler that runs silently in the background and displays a custom overlay notification when an event is due. Built with C# and .NET 10, no third-party dependencies.

---

## Features

- Schedule events by date and time with AM/PM support
- Custom WinForms overlay notification slides in at the center of your screen when an event fires
- Notification stays visible until you click to dismiss — so you won't miss it if you're in a game or another fullscreen app
- Automatically adapts to your system dark or light mode
- DPI-aware centering — works correctly at 100%, 125%, 150%, 200% scaling and on multi-monitor setups
- Background monitor process runs silently, checking for due events every 30 seconds
- Optional Windows startup registration so the monitor starts automatically after every reboot
- Full event history with option to clear
- All data stored locally in JSON files — no internet connection, no telemetry

---

## How It Works

The program runs as two separate processes:

**UI process** (`EventScheduler.exe`) — the interactive console menu you use to schedule and manage events. You only need this open when making changes. Closing it does not stop event monitoring.

**Background process** (`EventScheduler.exe --background`) — a hidden, windowless process that wakes up every 30 seconds, reads `events.json`, and fires an overlay notification for any events that are due. It marks them as fired and saves the updated state back to disk.

When you launch the UI, it automatically checks whether the background process is already running and starts it if not.

---

## Menu Options

| Option | Description |
|--------|-------------|
| 1. Schedule New Event | Enter month, day, year, hour, minute, AM/PM, and a description |
| 2. Remove Scheduled Event | Lists all pending events — select one by number to delete |
| 3. View Past Events | Shows all fired events in reverse chronological order, with option to clear history |
| 4. Startup Settings | Toggle whether the background monitor starts automatically with Windows |
| 5. Exit | Closes the UI — optionally kills the background process too |

---

## Notification Overlay

When an event fires, a 420×420 rounded popup slides down from the top of the screen into the center. It displays:

- A bell icon and **Event Scheduler** title
- Your event description
- The time the event was scheduled for
- A faint *"Click to dismiss"* hint at the bottom

The popup stays on screen indefinitely until clicked, then fades out. It respects your system theme — dark background with light text in dark mode, white background with dark text in light mode.

---

## Requirements

- Windows 10 or Windows 11
- [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

---

## Build

```bash
dotnet build -c Release
```

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The project targets `net10.0-windows` with `UseWindowsForms` enabled — no NuGet packages needed.

---

## Startup on Boot

On first launch the app prompts you to register as a Windows startup app. If you say yes, it writes entries to both:

- `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` — registers the executable
- `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run` — marks it as enabled so it shows correctly in **Settings → Apps → Startup**

You can toggle this at any time from **Option 4: Startup Settings** in the menu, or directly from Windows Settings.

---

## Data Files

Both files are created automatically next to the executable on first run.

| File | Contents |
|------|----------|
| `events.json` | All scheduled and past events |
| `settings.json` | Whether the startup prompt has been shown |

---

## Removing the Startup Entry Manually

If you ever need to remove the startup entry outside the app:

```powershell
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "EventSchedulerStartup"
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" -Name "EventSchedulerStartup"
```
