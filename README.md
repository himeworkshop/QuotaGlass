# QuotaGlass

A Windows desktop widget for the remaining Codex quota. It shows the plan and the usage windows reported by Codex, with reset countdowns and a notification at 20% remaining. A weekly-only account gets a single row.

## Run

Use 64-bit Windows with .NET Framework 4.8 and the Microsoft Store version of Codex signed in. Close any running copy of QuotaGlass before building. In Windows PowerShell, run the following from this directory.

```powershell
.\build.ps1
.\QuotaGlass.exe
```

Drag to move. Use the minus or plus button to change size. Right-click the panel or tray icon to sync, change the always-on-top setting, reposition, or quit. Choose **Language** for 繁體中文, 简体中文 or English. The preference is saved in `%LOCALAPPDATA%\QuotaGlass\language.txt`.

Right-click the widget or tray icon and toggle **Start at sign-in**. This manages the current user's `QuotaGlass.lnk` shortcut in `shell:startup`. Turning it off leaves the current session running. If Windows has disabled the entry, enable it under Settings > Apps > Startup. Rebuild after Codex updates if the saved CLI path stops working.

## Data and limitations

The widget queries the signed-in Codex CLI through the [app server](https://learn.chatgpt.com/docs/app-server) every three minutes and retries after a minute on failure. It also reads recent session logs in the local Codex home every 15 seconds for usage events. Local logs can be stale or belong to another account on shared computers. Check the source and timestamp before relying on a local reading. The widget does not calculate a remaining token count.

The optional `--test` and `--live-test` switches require recent local usage or a signed-in CLI respectively. Both save previews with actual usage data in the working directory. Keep these files private. QuotaGlass is an independent project.
