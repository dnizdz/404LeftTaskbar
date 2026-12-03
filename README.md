# 404LeftTaskbar

A taskbar on the left side of the screen and a classic Start menu for Windows 11.
One small `.exe`, no installer, no third-party libraries. It does not inject code into Explorer.

## Features

- **Left taskbar**: Start button, one button per window, pinned apps, drag any button to reorder.
- **Win+1 to Win+9**: opens the n-th button on the bar directly.
- **Tray icons** of your apps, plus Wi-Fi, volume (scroll to change) and battery.
- **Classic Start menu**: pinned items, all programs, search as you type, shell folders, power menu.
- **Dark menus and tooltips** that follow your Windows accent color.
- **Automatic updates** from this repository's releases (SHA-256 checked).

## Install

1. Download `404LeftTaskbar.exe` from [Releases](../../releases/latest).
2. Run it and choose **Yes** to install. It copies itself to `%LOCALAPPDATA%\Programs\404LeftTaskbar` and starts at sign-in. No admin rights needed.

The exe is not code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Click **More info**, then **Run anyway**.

## Uninstall or get the normal taskbar back

Right-click an empty part of the bar:

- **Exit (restore Windows taskbar)**: closes it until the next sign-in.
- **Uninstall 404LeftTaskbar**: removes it and its settings. Your taskbar pins stay in Windows.

If the Windows taskbar ever stays hidden, run `404LeftTaskbar.exe --restore-native`.

## Updates

The app checks this repository's latest release at start-up and once a day. A newer version is downloaded in the background, checked against its `.sha256` file, and installed at the next start (or right away with **Restart to update** in the bar's right-click menu). The only network calls are to `api.github.com` and the release downloads of this repository.

## How it works, and a note on antivirus

- The bar is a standard Windows app bar, so maximized windows stop at its edge. The Windows taskbar is set to auto-hide and hidden while the app runs, and restored on exit.
- To catch the Win key, the app uses a low-level keyboard hook. It only reacts to the Win key and Win+1..9 and never stores or sends keystrokes. Some antivirus tools flag any keyboard hook; the full source is here to check.
- Tray icons: the app registers its own notification-area window and forwards everything else to Explorer.

## Requirements

Windows 11, x64. Uses .NET Framework 4.8, which is part of Windows 11.

## Build from source

No SDK needed; the C# compiler that ships with Windows is enough:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # dist\404LeftTaskbar.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Release   # plus dist\404LeftTaskbar.exe.sha256
powershell -ExecutionPolicy Bypass -File build.ps1 -Install   # build, install for this user, restart
```

Release: bump `AssemblyVersion` in `src/App.cs`, run `build.ps1 -Release`, and attach both files in `dist\` to a GitHub release tagged `vX.Y.Z`.

## License

MIT, see [LICENSE](LICENSE).
