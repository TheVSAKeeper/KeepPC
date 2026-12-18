# What's new in KeepPC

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
