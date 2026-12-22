# What's new in KeepPC

## 1.5.0

- Compare CPU, memory, disk, and network charts on a shared timeline in process history. Open the chart picker and select the metrics you want. The charts update immediately.
- Scale each chart to the process peak to see small changes. Adjust the chart height or arrange several charts in two columns.
- Hover over the process list heading below the network chart to compare receive and send rates for physical adapters and all applications at the same sample. The application totals exclude VPNs and proxies to avoid counting the same traffic twice.
- While you hover over the network list, processes stay in place and their rates update with the chart. The relay stays at the bottom of the short list even when fewer applications are active.
- The network chart uses the full width. Its scale adjusts in steps, with the midpoint label drawn over the lines. Clicking the right edge of a long chart now selects the last visible sample.
- The diagnostic tools can measure window memory use, process table responsiveness, and Windows polling times. You can compare several runs in a single report.

## 1.4.0

- Open process history with the clock button. The summary includes every observed process instance, even after it exits. Select a peak time to see all processes present at that sample. In the terminal, use `keeppc history --processes`.
- To revisit a morning spike in the evening, select the entire session before starting the collector or run `keeppc monitor --whole-session`. The default is still 15 minutes. Keeping the full session uses more RAM as time passes. Export any process details you need before stopping the collector or updating KeepPC.
- Process rows show the parent, and properties opened from history show the launch chain. Optional launch recognition helps distinguish projects and actions behind `dotnet.exe` and other programs. It is off by default. Short labels stay in the window’s memory.
- External network shows receive and send rates across physical connections without counting tunnel traffic twice. The rate cards line up with other resources. The process table covers all connections and labels VPNs and proxies as relays. Expand the list without moving the chart. Run the collector or `keeppc network --seconds 3` as administrator for per-process rates in each direction.
- Utilization charts use a 0–100% scale. Memory and sensor charts show known limits. Rate charts scale automatically. A marker to the right of the network chart follows the latest three samples while the scale keeps peaks from the entire visible period in view.
- Run `keeppc cpu --number 0` as administrator to see up to three processes that used the most time on the selected logical CPU over one second.
- Storing and exporting history uses less memory. The desktop app reuses unchanged process rows. The edition for an installed .NET 11 runtime loads libraries directly from the EXE.
- The repository now includes 17 reproducible checks for history, the desktop app, the CLI and Windows counters. Run `./tools/run-probes.ps1 -List` to see them.

## 1.3.1

- Each edition now uses the same ZIP for installation and updates. Launch `KeepPC.Desktop.exe` after extracting a new ZIP. Automatic updates from 1.2.1 and 1.3.0 keep your existing desktop executable name.
- The .NET 11 ZIP uses the adjacent `keeppc.exe`. The standalone desktop EXE still extracts the CLI to your user profile.
- If you use 1.2.1, save any history you need before closing the window. This release also includes the changes from 1.3.0, including a signed update mirror and lower memory usage for sample history.

## 1.3.0

- Search the new offline feature guide for a CLI command or jump directly to a page. Filter the guide by release to see what changed.
- The CPU grid preserves spikes and dips even over an hour. Hover to highlight threads on the same core, or hold Ctrl to highlight processors sharing the L3 cache. On supported PCs you can see which processes use a selected logical processor.
- Hover over the top consumers to hold the list in place. Process properties show windows and resource usage. A second window reads process data from the shared collector and tells you when it needs an update.
- Process history uses less memory at the same sampling interval and retention period. History and CLI output distinguish zero GPU activity from missing data.
- The desktop app and CLI use a signed mirror when GitHub is temporarily unavailable. Portable keeps settings and logs alongside the app. A single EXE is enough for the .NET 11 desktop edition.
- Starting with 1.3.0, the desktop app saves chart history when installing the next update and marks the gap in measurements. Save any history you need before closing 1.2.1.

## 1.2.1

- Fixed CPU frequency readings on PCs where Windows kept reporting the base frequency. The ≈ symbol marks the estimated average over the sampling interval, including boost. CLI text output now uses `EstFreq`. The JSON field remains `FrequencyMhz`.
- Choose which theme buttons appear in the title bar or hide them all. KeepPC remembers your choice. Open the theme catalog from the appearance settings.
- The monitor now leaves more room for the chart. Hover over the process sort button to see tips and warnings for the selected sample. If the process list is hidden, hover over the chart mode button instead.

## 1.2.0

- Ctrl-click processes and choose Compare to see peaks on a shared scale over 15, 30 or 60 seconds. KeepPC restores the selection by process name after a restart.
- Pin processes and filter the list to show only pinned rows. Resize and reorder columns, track handle counts and request a normal window close for individual apps.
- Hold Shift to freeze the monitor, process list or comparison while sampling continues.
- KeepPC remembers the last page and chart settings. Choose KeepPC, Windows, light or dark mode, or install more themes from the catalog or a ZIP file.
- Pick one Windows x64 download. The portable ZIP includes .NET 11. The standard ZIP and EXE use the installed .NET 11 Desktop Runtime. A standalone keeppc.exe is available for terminal use.

## 1.1.0

- Desktop and CLI now update together. If the monitor is open, installation waits for it to close so you can save your history.
- Run `keeppc update status --json` to see installed versions and pending updates. Use `update check` to look for a release and `update install` to install it.
- A standalone CLI can update itself. When upgrading from 1.0.0, download the new `keeppc.exe` manually first.
- KeepPC verifies all checksums before replacing files and attempts to restore the previous set if installation fails.

## 1.0.0

- Monitor CPU, memory, storage, network and GPU activity on a second screen.
- Search, group and sort processes, customize columns and enable compact rows.
- Use `history` and `explain` to investigate spikes in the current session.
- Download the desktop app and CLI as standalone Windows x64 executables.
