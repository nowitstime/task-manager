# Better Windows Task Manager

A calmer task manager for Windows 11. It shows CPU, GPU, GPU memory, memory, network and drives at a glance, groups
processes into the apps they belong to, and points out what is unusual. It runs beside Windows' own Task Manager and
doesn't replace it.

GitHub builds and tests every change. To get a built copy, open the latest green run under
[Actions](https://github.com/nowitstime/task-manager/actions/workflows/build.yml), sign in to GitHub, and download
`BetterTaskManager` at the bottom. Unzip it and start `app\BetterTaskManager.exe`. It needs the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Build with `.\build.ps1` (needs the .NET 10 SDK). It writes to `app\` and runs the grouping tests.

| Program | What it does |
| --- | --- |
| `BetterTaskManager.exe` | The window. Starts the monitor if it isn't running. The Theme button picks light, dark or black, and the calmer or original style. `--theme` and `--style` do the same for one run |
| `Monitor.exe` | The background monitor. `--stop` stops it, `--startup on` or `off` sets start at sign-in |
| `Helper\Helper.exe` | Optional, for the CPU temperature and for which app uses the network and each drive. Does nothing until `tools\install-helper.ps1` installs it |
| `ShowApps.exe` | A plain text view of the groups. `--once` lists every app |
| `Probe.exe` | The stage 1 test program: raw readings, no monitor needed |

The monitor reads every two seconds, or every second while something is connected to it. It sends each
reading as a line of JSON over a named pipe that only the same Windows account can open. Grouping rules are
in `src/Core/Grouping.cs`. Corrections go in `%LOCALAPPDATA%\BetterTaskManager\corrections.json`, for example
`{ "Discord": "YourApps" }` (`YourApps`, `Background` or `Windows`). Errors go to `monitor.log` beside it.

Spikes are kept for 30 days in `history.db`, also in that folder. The limits are at the top of `src/Core/Spikes.cs`.

"Last 24 hours" stacks them: one line for each app and reading, with how often and how long. Full-screen games, fast
downloads and the upload that comes with a download are left out. Clicking a line opens its last seven days, shaded
where the monitor was running. A regular time is only named when it holds on at least four days and on more than half of
those recorded (`src/Core/SpikeLines.cs`). "This is normal" hides a line, not its warnings, and is saved in
`normal.json`. The numbers are the whole PC's, except for an app that competes with a full-screen one.

The same file keeps how many minutes each app spent at each level of use on each of the last 30 days. From that
the monitor learns what is normal, after an app has run on three days for two hours in all. An app is then
**unusual** when it uses over twice its normal high for three minutes and enough to matter. It **keeps growing**
when its memory climbs for an hour and a half without coming back down, which needs no learning. The limits are
at the top of `src/Core/Habits.cs`. Apps that are often busy, such as games, stop being listed as spikes. Full memory
stays listed even then, only without a warning.

To search, type anywhere in the window or press Ctrl+F. Esc clears it.

Clicking an app opens its row: what it is, where it runs from, and its parts, which always add up to the app
(`src/Core/AppParts.cs`). Browsers and apps built from one say what each process is for on its command line. That is read
only while the row is open and never kept. Other programs go by file name. A maker is only named when the file's signature
checks out, which needs no internet (`src/Core/Signature.cs`). "Look it up online" opens a Google search for the file name
and that maker, never the folder. Right-click an app or a part, or press Shift+F10, for the menu. Ending several parts, or
one that takes a window with it, asks first.

## Keeping it small

The goal is under 80 MB in RAM for the window and the monitor together, without using more CPU for it. Windows' own
interface kits start at 40 MB or more, so the window draws itself: `src/Window/Ui/` has the layout, text, shapes, mouse,
keyboard, menus and screen reader support, on top of one bare WinForms window. Only what changed is redrawn.
`src/Core/Tidy.cs` clears out used memory after every few megabytes, because .NET would otherwise let it pile up.

`--picture file.png` saves a picture of the window without showing it. `--only-end RowTest` lets nothing but the named
app be ended. **Always use it when testing with clicks or keys**, because End works on real apps.

An app is marked **Not responding** when Windows has called one of its windows stuck for about ten seconds.

## Network and drives

The second tab. Totals need no special rights. Virtual adapters such as Tailscale are left out, because their data
also passes through the real one. Drives without a letter only appear while something uses them. Which app uses the
network or a drive needs the helper. Without it, the app behind a busy drive is a guess ("Probably Steam"), based on
what each app reads and writes on all drives together, which includes data Windows had in memory. The limits for
notices are at the top of `src/Core/ActivityWatch.cs`.

## The helper

Windows gives some readings to administrators only. `tools\install-helper.ps1` installs a small Windows service for
them with one permission prompt, and `-Remove` takes it out again. The CPU temperature also needs PawnIO, a signed
sensor driver, which the same script installs unless it is run with `-NoTemperature`. The service accepts no requests
at all. It only sends amounts, never what was sent or which files were opened, and only the account that installed it
can listen. It uses LibreHardwareMonitorLib (MPL-2.0) and TraceEvent (MIT).

**End** asks an app's windows to close. After five seconds it offers **Force end**, and Windows asks for
permission if the app runs as administrator. Anything in the Windows group is always refused
(`src/Core/AppEnder.cs`).

"Part of Windows" is judged by folder and publisher name, not by checking the digital signature.

## Where the readings come from

| Reading | Source |
| --- | --- |
| CPU, total | `GetSystemTimes` |
| CPU and memory per process | `NtQuerySystemInformation`, one call for all processes |
| Memory, total | `GlobalMemoryStatusEx` |
| GPU use | `GPU Engine` counters, busiest engine. Video engines are shown apart, because they work beside the rest |
| GPU memory, total | `GPU Adapter Memory`, Dedicated Usage |
| GPU memory per process | `GPU Process Memory`, Local Usage |
| CPU temperature | The optional helper |
| Drives | `PhysicalDisk` counters |
| Network, total | `GetIfTable2`, real adapters only |
| Internet connection | `GetNetworkConnectivityHint` |
| Network and drive use per app | The optional helper, from Windows' kernel events |
| GPU name, size, temperature | `D3DKMTQueryAdapterInfo` |

GPU memory per process does not use Dedicated Usage because that counter can be far too high. On the
development PC it gave 25 GB for `dwm.exe` on a 24 GB card, while Local Usage adds up to the real total.
