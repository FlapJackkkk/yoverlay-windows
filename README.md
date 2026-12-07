# YOverlay (Windows)

A floating overlay that pops up over everything with a keyboard shortcut and is hidden from
screenshots and screen recordings. It has a notes tab, your AI chat sites (Gemini, Claude,
ChatGPT, Copilot) signed in with your own accounts, a mini browser, and a screenshot tool that
drops the capture straight into an AI chat. This is the Windows port of the macOS YOverlay.

> Use it on your own PC. It is not for getting around monitoring on a computer someone else
> manages, such as a school or work device, where security software will likely block it.

## Features

- **Global shortcut.** Ctrl+Shift+Y opens and hides the overlay (Alt+Shift+Y and Ctrl+Alt+Space are options). Esc hides it.
- **Floats above everything**, always on top.
- **Hidden from capture** via `WDA_EXCLUDEFROMCAPTURE` — left out of screenshots, recordings and screen sharing (a setting).
- **Notes** saved to disk as you type.
- **AI tab** with a dropdown for Gemini, Claude, ChatGPT and Copilot — the real sites, your own logins, no API keys.
- **Mini browser** with an address bar.
- **Screenshot to AI** with Ctrl+Alt+Y: drag an area (or click for the whole screen) and it pastes into the AI chat.
- **Settings:** shortcut, opacity, hide-from-capture, notes text size, browser home page, start-at-login.
- Tray icon, starts at login, only one copy runs at a time.

## Requirements

- Windows 10 (version 2004 or later) or Windows 11.
- The AI tabs use the Microsoft Edge WebView2 Runtime (already on Windows 11; on Windows 10, install it from microsoft.com if the tabs stay blank).

## Build

Built with the .NET 8 SDK. This repo is cross-built on a Mac in the original project; on Windows:

```
dotnet publish -c Release
```

The output is a single self-contained `YOverlay.exe` under `bin/Release/net8.0-windows/win-x64/publish/`.

## Install

Double-click `YOverlay.exe`. It copies itself to `%LOCALAPPDATA%\YOverlay`, starts at sign-in, and
runs. Windows SmartScreen will warn that the publisher is unknown (the exe is unsigned): click
**More info → Run anyway**. Uninstall from the tray icon's menu.

## License

MIT — see [LICENSE](LICENSE).
