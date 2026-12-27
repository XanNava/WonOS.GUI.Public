# WonOS.Gui (the host)

The program window. It owns the docking, the command windows (one Shell process each), and the loading of everything that
reloads while it runs: the panels, the tab bar and the panel packages. It never touches Core.

| | |
|---|---|
| Project file | `WonOS.Gui.csproj` (`Uno.Sdk/6.7.30`, `net10.0-desktop`, exe; assembly and namespace `WonOS.Gui`) |
| References | `WonOS.Hosting`, `WonOS.Graphics`, `WonOS.Gui.Abstractions`, `WonOS.Panels.Commands`; package `Mono.Cecil` 0.11.6 |
| Builds but does not reference | `WonOS.Gui.Panels` and `WonOS.Gui.Chrome` (`ReferenceOutputAssembly="false"`): it loads them at run time. The panels project is not in this repository: a copy without one still builds and runs |
| Level | 3, host |
| Changing it costs | **a GUI restart**: View > Panels > Rebuild and restart GUI, or write `%AppData%\WonOS\Gui\restart-request` |

For how to run and publish it, see `..\README.md`. In short: `dotnet run --project WonOS.Gui -f net10.0-desktop`, with the
.NET 10 SDK and the main WonOS solution beside this one (`Directory.Build.props` sets `WonOSRoot`,
`WonOSShellProject`, `WonOSPanelsProject` and `WonOSChromeProject`; they are baked into the GUI as assembly
metadata and read by `BuildDefaults`).

## How it fits

```
WonOS.Gui.exe
 ├─ one Shell per command window    dotnet run --project <Shell> -- --host      stdin/stdout JSON (WonOS.Hosting)
 ├─ hot panels                      WonOS.Gui.Panels.dll, collectible PanelsLoadContext
 ├─ hot tab bar                     WonOS.Gui.Chrome.dll, collectible context (BasicTabBar until it loads)
 └─ panel packages                  Panels\<Name>\Commands and \Gui, a collectible PackageLoadContext per part
```

The GUI talks to the Shell with `Gui.ShellSession`. Panels reach Core with `Host.CallAsync`, which becomes a `call` message.
Panels see the host only through `WonOS.Gui.Abstractions`.

## What is in it

| Area | Files |
|---|---|
| Window and docking | `Gui.MainWindow.cs` (+ `Gui.Main.Window.Restart.cs`: restarting the Shells, layout, theme, shutdown), `Gui.Docking.cs` (+ `Gui.Dock.Manager.Layout.cs`: docking, persistence), `Gui.DockHost.cs` (+ `Gui.Dock.Host.Tabs.cs`: the tab bar's host side, and where a dragged tab can land; following the pointer is the hot tab bar's, `WonOS.Gui.Chrome\TabDrag.cs`), `Gui.DragPreview.cs`, `Gui.BasicTabBar.cs`, `Gui.Workbench.cs` |
| Panel hosts | `Gui.CommandPanel.cs` (a command window), `Gui.ServiceViewPanel.cs` (a service's window), `Gui.SettingsPanel.cs` |
| Hot loading | `Gui.HotPanels.cs` (`PanelCatalog`, `PanelsLoadContext`, `PanelHost`), `Gui.Hot.Panel.Shared.cs` (`HotPanel`, `SharedValues`, `ScopedSharedValues`), `Gui.HotChrome.cs` (`ChromeCatalog`), `Gui.HotPackages.cs` (`PackageCatalog`), `Gui.PanelWeaver.cs` |
| What every panel gets | `Gui.PanelLoading.cs` (loading state), `Gui.PanelInput.cs` and `Gui.PanelInput.Hooks.cs` (the input pipe), `Gui.PanelOutput.cs` (the output pane), `Gui.PanelTools.cs` (refresh and gear), `Gui.PanelNotes.cs`, `Gui.PanelSaving.cs` |
| Restarting | `Gui.Restart.cs`, `Gui.RestartRequests.cs`, `Gui.Handover.cs`, `Gui.ShellUpdates.cs` |
| The Shell | `Gui.ShellSession.cs`, `Gui.Secrets.cs` (the GUI's copy of `SecretFlags`), `Gui.AiCommandDialog.cs` |
| Other programs and the phone | `Gui.Link.cs` (a local HTTP link), `Gui.PanelApi.cs` (a program with a link key looks at a panel and clicks in it), `Gui.Phone.Gateway.cs`, `Gui.Phone.Http.cs`, `Gui.Phone.Link.cs`, `Gui.Phone.Store.cs`, `Gui.Phone.Wiring.cs` |
| Look and platform | `Gui.Settings.cs`, `Gui.Style.cs`, `Gui.Theme.cs`, `Gui.Fonts.cs`, `Gui.FileIcons.cs`, `Gui.ClearBackdrop.cs`, `Gui.SkiaGraphics.cs`, `Gui.Platform.cs`, `Gui.CaptureGuard.cs`, `Gui.LicenseNotice.cs` |
| Time and recording | `Gui.Recorder.cs`, `Gui.RecordButton.cs`, `Gui.InputTap.cs`, `Gui.Sleep.cs`, `Gui.Usage.cs` |
| Debugging | `Gui.StateDump.cs` |
| Entry | `App.cs` (code-only app: no `App.xaml`), `Platforms\Desktop\Program.cs` (X11, Linux framebuffer, macOS, Win32; with a see-through backdrop it switches to software rendering on Win32) |

## What it does while it runs

- **Hot panels.** A saved `.xaml` in the panels project is read from disk and the panels showing it reload; a saved `.cs`
  rebuilds the project in the background, loads it into a fresh collectible context and unloads the old one when nothing
  uses it. A failed build keeps the last good version and reports the errors.
- **Hot tab bar** (`Gui.HotChrome`): the same for `WonOS.Gui.Chrome`. The host keeps the dock tree and the dragging; the
  bar only draws and reports clicks.
- **Panel packages** (`Gui.HotPackages`): each part of each package is fingerprinted, built only when its sources changed,
  and loaded in its own context. The details are in `Panels\README.md`.
- **Weaving** (`Gui.PanelWeaver`, Mono.Cecil): as the panels assembly loads, every `x.Click += h` style subscription is
  rewritten in memory to go through the panel's input pipe. The build output stays the plain build. A file named `no-weave`
  in `%AppData%\WonOS\Gui` turns it off for the next load.
- **Shell updates** (`Gui.ShellUpdates`): watches the Shell's sources, trial-builds into a scratch folder, waits until
  nothing is running, counts down 10 seconds and restarts every Shell.
- **Starting several command windows** (a restored layout, a Shell update): the first Shell, of a window that is showing,
  builds alone; the others wait for it and then run that build, three at a time (`MainWindow.StartShells`,
  `CommandPanel.Start(after)`, `ShellSession.PrebuiltGate`; `dotnet run --no-build` and `WONOS_CORE_BUILT`). If the
  first one fails, or a source was saved since it started, they build one at a time.
- **Restart without a gap** (`Gui.Handover`): a trial build into `%LocalAppData%\WonOS\gui-builds\a` or `b` (the slot
  that isn't running), the new GUI started with `--handover <pipe>`, and the old one closes only once the new one says
  `ready`.
- **The Link** (`Gui.Link`): HTTP on `127.0.0.1` only, from port 47611 (47610 is the front door for several WonOS at once:
  `Gui.Instance.cs` claims this GUI's name, `Shared.Router.*.cs` forwards by the `X-WonOS-Instance` header), listening once a key exists. A program asks for a key
  by writing its name to `link-request`; the key is kept DPAPI-protected and only hashes are stored.
- **First-run license notice** (`Gui.LicenseNotice`): shown before any Shell starts; the text is the `LICENSE.md` beside this
  project, embedded in the build. The agree button stays off until the text has been scrolled to its end.

## Files it keeps

`settings.json`, `state.json`, `theme.json`, `gui.log` and the request files live in `WonOS\Gui` under the per-user
application-data folder (`%AppData%` on Windows, `~/.config` on Linux, `~/Library/Application Support` on macOS).
Notes for each panel are in `%AppData%\WonOS\notes`, outside any repository.
Panel packages kept outside this repository are registered in `%AppData%\WonOS\packages` (see `Panels\README.md`).

`close.log` (same folder) says when each window started, from which path, and how each close went: every step and how long it
took (`Gui.CloseProgress.cs`, which also draws the closing bar). A close with no `closed in` line hung or was ended.

To see what a running GUI is doing without clicking in it: write any text to `%AppData%\WonOS\Gui\state-request` and read
`app-state.json` (every field of every WonOS object, found by reflection; secrets hidden).

## Export and import the layout

File > **Export layout...** writes one JSON file (`layout-bundle`, version 1) with the window layout and look: `Gui\state.json`, `Gui\settings.json`,
`Gui\theme.json` and `view-settings.json`, and nothing else (no keys, no databases, no worker files). The layout is saved first. The two
machine-bound settings (`shellPath`, `effectiveShellPath`) are left out. File > **Import layout...** reads such a file, asks, and only STAGES it
(`Gui\layout-import`); the next start applies it (`LayoutTransfer.ApplyPendingAtStart`, the first thing `Program.Main` does), after copying what it
replaces to `Gui\layout-backups\<yyyyMMdd-HHmmss>` (the newest 10 are kept). The exporter's data folder is rewritten to this machine's in every path
and `Alexander.adb` / `WonOS.adb` to the local name, so the same file moves Alexander's setup into WonOS (which has the same two menu items).
Files: `Gui.LayoutBundle.cs` (the format: pure code), `Gui.LayoutTransfer.cs` (menu actions and dialogs), `Gui.LayoutFileDialog.cs` (the Windows file dialogs).

## Rules

- Anything new should be hot if it can be: panel code plus, if it needs the Shell side, a Core named call. A new member on
  `IPanelHost` restarts the GUI.
- If you must change the panel interface: edit `PanelHost` here first and `WonOS.Gui.Abstractions` **last**. The GUI
  notices an interface change, trial-builds itself, counts down and relaunches.
- The host can't reference the panels (they are reloadable), so it reaches them through Abstractions, shared values, or files
  beside the settings (as `Gui.PanelApi` does).
- Build to a scratch folder, never over the running GUI's `bin`: `dotnet build <project> -p:OutDir=<scratch>\`.
- The panels, the tab bar and the packages are built by the running GUI into their own `obj` folders. A second build of the
  same project fails with CS2012. Build a copy elsewhere to check them.

## First launch and the terminal command

`Gui.FirstLaunch.cs` asks for a user name right after the license notice. The popup says that the name is also the
terminal command that starts WonOS. The answer is kept in `%AppData%\WonOS\Gui\profile.json`; `Gui.LaunchCommand.cs`
writes the launcher `%LocalAppData%\WonOS\bin\<name>.cmd` (it starts the GUI exe that is running) and puts that folder
at the front of the user PATH (HKCU only). At every later start the launcher is pointed at the running build again,
because the GUI alternates between build slots. `WONOS_SKIP_FIRST_LAUNCH=1` skips the popup (scripts and tests).
To ask again, delete `profile.json` (and the old `<name>.cmd`). The name box has its whole text selected when the popup opens
(typing replaces it), and the button says "Save" in the theme's accent colour.

## Export and import the layout

File > **Export layout...** writes one JSON file (`layout-bundle`, version 1) with the window layout and look: `Gui\state.json`, `Gui\settings.json`,
`Gui\theme.json` and `view-settings.json`, and nothing else (no keys, no databases, no worker files). The layout is saved first, so the file is
what is on screen. The two machine-bound settings (`shellPath`, `effectiveShellPath`) are left out.
File > **Import layout...** reads such a file, asks, and only STAGES it (`Gui\layout-import`); the next start applies it
(`LayoutTransfer.ApplyPendingAtStart`, the first thing `Program.Main` does, before anything reads the files), so a running window is never
overwritten. The files it replaces are copied to `Gui\layout-backups\<yyyyMMdd-HHmmss>` first (the newest 10 are kept). The exporter's
data folder is rewritten to this machine's in every path, and `Alexander.adb` / `WonOS.adb` is renamed to the other name, so a layout made in Alexander
can be imported into WonOS and back. A bundle over 16 MB, a newer version, a damaged part or a name outside the four is refused or ignored (a name can never be a path).
Files: `Gui.LayoutBundle.cs` (the format: pure code, no UI), `Gui.LayoutTransfer.cs` (the menu actions and dialogs),
`Gui.LayoutFileDialog.cs` (the Windows file dialogs; elsewhere the dialog asks for a path).

`Gui.LegacyData.Shared.cs` is `Platform\Shared\Shared.LegacyData.cs` linked in: it copies the old `%AppData%\Alexander`
into `%AppData%\WonOS` once, before any setting is read.
