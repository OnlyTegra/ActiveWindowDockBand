# ActiveWindowDockBand

[![Build & Test](https://github.com/OnlyTegra/ActiveWindowDockBand/actions/workflows/build.yml/badge.svg)](https://github.com/OnlyTegra/ActiveWindowDockBand/actions/workflows/build.yml)
![PowerToys Command Palette](https://img.shields.io/badge/Command%20Palette-0.9%2B-0EA5E9)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)
![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)

A native **PowerToys Command Palette Dock** extension that displays the **active window title and live app icon** in real time — inspired by the active window modules in **Waybar**, **Polybar**, and **Hyprland**.

<!-- Screenshot / GIF placeholder: add your Dock capture here -->
<!-- ![ActiveWindowDockBand Preview](docs/preview.gif) -->

## Features

- **Event-driven Win32 tracking (zero polling):** Uses `SetWinEventHook` (`EVENT_SYSTEM_FOREGROUND` + `EVENT_OBJECT_NAMECHANGE` with `WINEVENT_OUTOFCONTEXT`) on a dedicated message-pump thread.
- **Waybar-style title normalization (`AppTitleNormalizer`):** Converts raw Windows titles into a clean, consistent `App — Context` format with curated rules and a universal `FileVersionInfo` fallback.
- **Live active app icon:** Extracts the foreground window/process icon (`WM_GETICON` → `GetClassLongPtrW` → `ExtractIconExW`), encodes it with a pure C# AOT-safe PNG encoder, caches icons per executable, and falls back cleanly on Desktop/shell surfaces.
- **Adaptive Dock width:** Uses PowerToys Dock label-width extended attributes (`MinLabelWidth = 0`, `MaxLabelWidth = Nch`) so short titles stay compact and longer titles expand naturally up to your safety limit.
- **UWP support:** Resolves the true app process inside `ApplicationFrameHost` windows via `EnumChildWindows`.
- **Safe Unicode truncation:** Truncates on grapheme cluster boundaries with `…` (`\u2026`) so emojis and combining marks are never split.
- **Quick actions & details flyout:** Copy full title, copy process name, or open the **Active Window** details page (normalized title, raw title, process name, executable path, window class, HWND, surface type).

## Supported App Normalization

All unknown applications automatically fall back to `FileVersionInfo` (`ProductName` / `FileDescription`, cached per executable) and invert trailing `Context - AppName` patterns into `AppName — Context`.

| Category | Examples | Normalized Output |
| --- | --- | --- |
| **Browsers** | Chrome, Edge, Firefox, Brave, Opera / Opera GX, Vivaldi, Zen, Arc, Floorp, LibreWolf, Waterfox | `Chrome — New Tab`, `Edge — GitHub` *(strips browser name, profiles, `InPrivate`, and `and X more pages` counters)* |
| **Editors & IDEs** | VS Code, Cursor, Windsurf, Antigravity, Visual Studio, Rider, IntelliJ IDEA, PyCharm, WebStorm, CLion, GoLand, Notepad++, Notepad | `VS Code — Program.cs (ActiveWindowDockBand)` *(or `VS Code — Program.cs` when tight)* |
| **Chat & Media** | Discord, Telegram, WhatsApp, Slack, Teams, Spotify, VLC | `Discord — #general`, `Spotify — Artist - Track`, `Spotify` *(when idle)* |
| **System & Terminals** | File Explorer, Windows Terminal, PowerShell, Command Prompt, Task Manager, Settings | `Esplora file — Download`, `Terminal — PowerShell`, `PowerShell — Admin` |
| **Games & Launchers** | Steam, Epic Games, Riot Client, League of Legends, VALORANT, World of Warcraft, CS2, Dota 2 | `League of Legends — Client`, `World of Warcraft` *(strips `(TM)`, `DX12`, `(64-bit)`)* |
| **Any other app** | Unknown `.exe` executables | `ProductName — Context` *(or `ProductName` when empty/duplicate)* |

## Settings

Configure the extension directly in **Command Palette → Settings → Extensions → Active Window**:

| Setting | Default | Description |
| --- | --- | --- |
| **Max title length** | `80` | Maximum characters shown before truncating with `…` (`10–200`, or `0` with adaptive width for the `120` safety cap). |
| **Normalize app titles (Linux style)** | `true` | Formats titles cleanly as `App — Context`. Disable to display raw Windows titles. |
| **Adaptive label width** | `true` | Lets the Dock band expand naturally with the active window title up to the max length. |
| **Show active app icon** | `true` | Displays the live icon of the active app (falls back to the Active Window badge on Desktop or when disabled). |
| **Empty / Desktop label** | `Desktop` | Label shown when the desktop or a shell surface has focus. |
| **Show Active Window subtitle** | `true` | Displays `Active Window • <App>` below the title (hidden in Compact dock mode). |
| **Ignore Command Palette focus** | `true` | Keeps showing the previous active window when interacting with Command Palette or its Dock. |

## Installation

### Prerequisites

- **Windows 10 (build 19041+)** or **Windows 11** (`x64` or `ARM64`)
- **PowerToys Command Palette 0.9+** with Dock enabled

### Option 1 — Install from Release `.msix`

1. Download `ActiveWindowDockBand_1.0.0.0_x64.msix` and `ActiveWindowDockBand.cer` from the [Releases](https://github.com/OnlyTegra/ActiveWindowDockBand/releases) page.
2. Trust the self-signed certificate (one-time setup, run PowerShell as Administrator):
   ```powershell
   Import-Certificate -FilePath .\ActiveWindowDockBand.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   ```
3. Install the package:
   ```powershell
   Add-AppxPackage -Path .\ActiveWindowDockBand_1.0.0.0_x64.msix
   ```
4. Restart **PowerToys Command Palette**.

### Option 2 — Build & install from source (Developer Mode)

Requires **.NET 10 SDK** and **Developer Mode** enabled in *Settings → System → For developers*.

```powershell
git clone https://github.com/OnlyTegra/ActiveWindowDockBand.git
cd ActiveWindowDockBand
.\install.ps1
```

`install.ps1` automatically detects `x64`/`ARM64`, builds `Release`, registers the generated `AppxManifest.xml`, and restarts Command Palette.

## Enable in the Dock

1. Open **PowerToys Command Palette**.
2. Go to **Settings → Dock**.
3. Add the **Active Window** band to your preferred Dock slot.

## Project Structure

| Project | Description |
| --- | --- |
| `ActiveWindowDockBand.Core` | Pure Win32 & formatting library (`ActiveWindowTracker`, `AppTitleNormalizer`, `WindowTitleFormatter`, `WindowIconExtractor`, `PngEncoder`). |
| `ActiveWindowDockBand` | Out-of-process COM/WinRT MSIX extension (`CommandProvider`, `ActiveWindowDockItem`, `ActiveWindowDetailsPage`, `AppIconResolver`, `SettingsManager`). |
| `ActiveWindowDockBand.Tests` | xUnit test suite covering title normalization, formatting/truncation, PNG encoding, icon caching, and tracker lifecycle. |

## Build & Test

```powershell
dotnet restore ActiveWindowDockBand.sln -p:Configuration=Release -p:Platform=x64
dotnet build ActiveWindowDockBand.sln -c Release -p:Platform=x64 --no-restore
dotnet test ActiveWindowDockBand.Tests/ActiveWindowDockBand.Tests.csproj -c Release -p:Platform=x64 --no-build
```

## Microsoft Store Packaging

This project is structured for clean MSIX packaging (`AppListEntry="none"`, complete scaled & unplated Windows 11 assets, light/dark Dock icons). See [STORE_SUBMISSION.md](STORE_SUBMISSION.md) for the exact Partner Center identity fields and `runFullTrust` certification notes.

## License

Released under the [MIT License](LICENSE).
