# What's new in KeepPC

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
