#!/bin/zsh
# Builds the Windows YOverlay on this Mac and packages dist/YOverlay-Windows.zip
# (YOverlay.exe + How to install.txt). Needs the .NET 8 SDK in ~/.dotnet.
set -e
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
~/.dotnet/dotnet publish -c Release -nologo -v quiet
rm -rf dist
mkdir -p dist/YOverlay-Windows
cp bin/Release/net8.0-windows/win-x64/publish/YOverlay.exe dist/YOverlay-Windows/

cat > "dist/YOverlay-Windows/How to install.txt" <<'EOF'
YOverlay for Windows: a floating overlay with Notes, AI (Gemini / Claude / ChatGPT / Copilot),
a mini browser and a screenshot tool. Needs Windows 10 (2004 or later) or Windows 11.

INSTALL
1. Double-click YOverlay.exe.
   Windows will probably say "Windows protected your PC" because the app isn't from a
   known publisher. Click "More info", then "Run anyway".
2. A box says YOverlay is installed. Click OK. It now starts by itself when you sign in.

USE
- Ctrl+Shift+Y opens and hides it. Esc hides it too.
- Ctrl+Alt+Y takes a screenshot: drag over an area (or click for the whole screen,
  Esc to cancel) and the picture is pasted into the AI chat box.
- Sign in to Gemini, Claude, ChatGPT and Copilot inside it once; they stay signed in.
- The gear has settings. The YOverlay icon by the clock (click ^ if you don't see it)
  has Open, Screenshot, Pause shortcuts, Quit and Uninstall.

UPDATE
Double-click the new YOverlay.exe. It replaces the old one; notes and logins are kept.

UNINSTALL
Right-click the YOverlay icon by the clock and choose "Uninstall YOverlay".

If the AI tabs stay blank, install "Microsoft Edge WebView2 Runtime" from microsoft.com
(Windows 11 already has it).
EOF

(cd dist && zip -qr YOverlay-Windows.zip YOverlay-Windows)
echo "Made dist/YOverlay-Windows.zip ($(du -h dist/YOverlay-Windows.zip | cut -f1))"
