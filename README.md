# AERIX

A free, open-source gaming optimizer for Windows 10 and 11. AERIX shows what each setting does,
backs up the original before changing it, and lets you undo any change with one click.

**[Website](https://michcnry-dev.github.io/aerix/) · [Download](https://github.com/michcnry-dev/aerix/releases/latest) · Version 0.2.0**

![AERIX home screen](website/assets/shot-home.jpg)

## What it does

| Section | What's inside |
|---|---|
| **Home** | Live CPU, memory and GPU usage. A Performance Score that rates how well Windows is set up for gaming (not an FPS prediction), with findings you can fix. **Optimize Now** runs the steps you choose and reports each result. |
| **Gaming** | Windows gaming settings and power plan. **Roblox** and **VALORANT** tabs with a live game monitor, PC checks and setting guides. **NVIDIA** tab with live GPU readings and driver settings (global and per game) through NVIDIA's own driver API. |
| **Optimization** | **Windows**: animations and other documented settings. **Processes**: CPU, GPU and memory per app. **Startup**: startup apps and scheduled tasks, reversible. **Network**: ping monitor, DNS choice and speed test. **Cleanup**: temp files, Recycle Bin, what's using space. **Maintenance**: Windows repair tools, registry backup, restore everything. |
| **Settings** | Appearance, start with Windows, backups and undo, Windows restore point, data folder. |

## Safety rules

- Never disables Windows Security/Defender, Firewall, Windows Update or essential services.
- Uses only documented Windows and driver interfaces, with no undocumented registry tweaks.
- Saves the original value of a setting to `%LOCALAPPDATA%\Aerix\backups.json` before changing it, checks the change worked and rolls back if it didn't.
- Runs without administrator rights. The few features that need admin are labelled.
- Never deletes personal files, never touches game files or anti-cheat software.
- No FPS promises: text says what a setting does, not imagined gains.
- No account, ads or analytics. See the [privacy page](https://michcnry-dev.github.io/aerix/privacy.html).

## Build from source

Requires the .NET 8 SDK.

```powershell
dotnet build Aerix.sln
dotnet run --project src/Aerix.App
dotnet test
```

To build the installer (requires Inno Setup 6):

```powershell
./installer/build.ps1
```

This writes a self-contained `dist\AERIX\AERIX.exe` and `dist\installer\AERIX-Setup-<version>.exe`.

## Project layout

```
src/Aerix.Core     System logic, no UI: tweaks and the tweak engine, backups, optimizer,
                   cleanup, processes, network, NVIDIA (NVAPI/NVML), games, logging
src/Aerix.App      WPF interface (MVVM)
tests/Aerix.Tests  xUnit tests (use fakes and a temp folder; never change Windows)
installer/         Inno Setup script and build script
website/           The project website (published with GitHub Pages)
```

## License

[MIT](LICENSE). AERIX is an independent project and is not affiliated with or endorsed by
Microsoft, NVIDIA, Roblox Corporation or Riot Games.
