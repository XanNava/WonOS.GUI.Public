# WonOS.Gui (Uno Platform)

> **⚠️ Read the license before you use this software.**
>
> WonOS.Gui is part of WonOS, which is **proprietary, source-available
> software, not open source.** Using it requires a paid yearly license that you request
> from the author and that is granted per person. Pricing starts at **$10/year**;
> companies pay for every person who uses it (10 or more employees: $100 per person).
>
> - **No AI use** of any kind on this code (no scanning, no assistants, no training)
>   without personal written permission.
> - **No reverse engineering.** **No educational use.**
> - **No warranty and no security guarantee.**
>
> Full terms: **[LICENSE.md](LICENSE.md)**. By downloading or using the software you agree
> to them, including the argument on AI authorship (Section 13 and Exhibit A), and to be
> held to it.

Cross-platform front end for the WonOS Shell: Windows, macOS and Linux
from one `net10.0-desktop` build (Uno Platform, Skia rendering).

The GUI never touches Core. Each command window launches the Shell with
`--host` and talks to it over stdin/stdout (WonOS.Hosting); the Shell
builds, loads and rebuilds Core itself.

## Requirements

- .NET 10 SDK
- The main WonOS solution next to this one (see `Directory.Build.props`),
  with WonOS.Graphics, WonOS.Hosting and the Shell's host mode.
- Linux: an X11 session (or the framebuffer), plus the usual Skia/fontconfig
  libraries.

## Run

    dotnet run --project WonOS.Gui -f net10.0-desktop

## Publish

    dotnet publish WonOS.Gui -c Release -f net10.0-desktop -r win-x64   --self-contained
    dotnet publish WonOS.Gui -c Release -f net10.0-desktop -r osx-arm64 --self-contained
    dotnet publish WonOS.Gui -c Release -f net10.0-desktop -r linux-x64 --self-contained

## Files

Settings and state (`settings.json`, `state.json`, `gui.log`) live in
`WonOS/Gui` under the per-user application-data folder:
`%AppData%` on Windows, `~/.config` on Linux,
`~/Library/Application Support` on macOS.

## Project docs

Each project has a `README.md` beside its code.

| Project | README |
|---|---|
| The host (window, docking, command windows, loading of everything hot) | [WonOS.Gui](WonOS.Gui/README.md) |
| The contract between the GUI and what it loads | [WonOS.Gui.Abstractions](WonOS.Gui.Abstractions/README.md) |
| The hot panels | [WonOS.Gui.Panels](WonOS.Gui.Panels/README.md) |
| The hot tab bar | [WonOS.Gui.Chrome](WonOS.Gui.Chrome/README.md) |
| The command framework panel packages are built on | [WonOS.Panels.Commands](WonOS.Panels.Commands/README.md) |
| Panel packages (Git is the first) and their checks | [Panels](Panels/README.md), [Panels/Git](Panels/Git/README.md), [Panels/Tests](Panels/Tests/README.md) |
| The cloud relay | [WonOS.ProxyServer](WonOS.ProxyServer/README.md) |
| The phone app | [WonOS.UI.Mobile](WonOS.UI.Mobile/README.md) |
| The page reader (a Chrome extension) | [WonOS.UI.Browser](WonOS.UI.Browser/README.md) |
| PowerShell helpers | [Tools](Tools/README.md) |

The Shell, Core and the services are in the `WonOS` repository.