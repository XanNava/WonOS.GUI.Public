# Panel packages

WonOS.Gui is the window and what panels plug into. **It comes with no panels of its own**: you make a **panel
package** and **register** it.

A package is one folder, named after the panel, holding two projects:

```
Notes\
  Commands\                     what the panel does: an exe
    WonOS.Panel.Notes.csproj
    Program.cs
    NotesCommands.cs
  Gui\                          what is shown inside WonOS
    WonOS.Panel.Notes.Gui.csproj
    NotesPanel.cs
    NotesPanel.xaml             read from disk at run time, not compiled
```

The two parts **build, load and reload separately**. They share no compile-time type: the view calls
`Host.Commands.RunAsync([...])` and reads back text or JSON. The framework they are built on is
`WonOS.Panels.Commands` (see its README).

## Registering

The GUI looks in this folder (`WonOS.GUI\Panels`) and in `%AppData%\WonOS\packages`
(`WONOS_PACKAGES` moves it; the GUI makes it at start). Keep your package wherever you like and either:

- put the package folder itself in `%AppData%\WonOS\packages`, or
- put a text file there named `<anything>.package` with one path a line (`#` starts a comment; environment variables
  work). A path is a package folder, or a folder that holds packages.

The running GUI picks up a new or removed registration by itself. Two packages with one name: this folder wins, then
the registration folder, then the `.package` files. A registered package runs inside WonOS and can do whatever
WonOS can: register only code you trust.

A whole project of panels (one assembly, `net10.0-desktop`, assembly name `WonOS.Gui.Panels`) can be registered the
same way: a `<anything>.panels` file holding the path of its `.csproj` (read when the GUI starts).

## A whole package

The project files say `$(WonOSGuiRoot)`, which the GUI sets when it builds, so the package can live anywhere.

`Notes\Commands\WonOS.Panel.Notes.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(WonOSGuiRoot)\WonOS.Panels.Commands\WonOS.Panels.Commands.csproj" />
  </ItemGroup>
</Project>
```

`Notes\Commands\Program.cs`

```csharp
using WonOS.Panels.Commands;

return await PanelCommandProgram.RunAsync(new NotesCommands(), args);
```

`Notes\Commands\NotesCommands.cs`

```csharp
using WonOS.Panels.Commands;

public sealed class NotesCommands : PanelCommandApp {
    public override string Name => "notes";
    public override string Description => "Reads the notes in a folder.";

    protected override void Define(PanelCommandBuilder commands) {
        commands
            .Run("list", "Lists the note files in a folder.", ListAsync,
                PanelFlag.Value("--path", "Folder to read."))
            .Gui("clear", "Empties the panel.");
    }

    private static Task<PanelCommandResult> ListAsync(PanelCommandContext context, CancellationToken cancellationToken) {
        var folder = context.Value("--path", Directory.GetCurrentDirectory());

        if (!Directory.Exists(folder)) {
            return Task.FromResult(PanelCommandResult.Fail($"There is no folder {folder}."));
        }

        var names = Directory.EnumerateFiles(folder, "*.txt").Select(file => Path.GetFileName(file));
        return Task.FromResult(PanelCommandResult.Ok(string.Join(Environment.NewLine, names)));
    }
}
```

`Notes\Gui\WonOS.Panel.Notes.Gui.csproj`

```xml
<Project Sdk="Uno.Sdk/6.7.30">
  <PropertyGroup>
    <TargetFrameworks>net10.0-desktop</TargetFrameworks>
    <OutputType>Library</OutputType>
    <UnoSingleProject>true</UnoSingleProject>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UnoFeatures></UnoFeatures>
    <!-- Keeps Uno from compiling the .xaml files as pages. -->
    <DefaultItemExcludes>$(DefaultItemExcludes);**\*.xaml</DefaultItemExcludes>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(WonOSGuiRoot)\WonOS.Gui.Abstractions\WonOS.Gui.Abstractions.csproj" />
  </ItemGroup>
</Project>
```

`Notes\Gui\NotesPanel.cs`

```csharp
using WonOS.Gui.Panels;

using Microsoft.UI.Xaml.Controls;

[Panel("notes", "Notes", Xaml = "NotesPanel.xaml", Icon = 0xE70B, Group = PanelGroup.Application)]
public sealed class NotesPanel : PanelLogic {
    protected override void OnAttached() {
        Load();
    }

    private async void Load() {
        var answer = Host.Commands is { } commands
            ? await commands.RunAsync(["list", "--path=" + Host.ActiveFolder])
            : new PanelCommandOutput(1, "No commands.");
        Part<TextBlock>("Body").Text = answer.Text;
    }

    // Commands marked Gui arrive here; flag names come without the dashes.
    public override Task<string?> OnGuiCommandAsync(string command, IReadOnlyDictionary<string, string> arguments) {
        if (command != "clear") {
            return base.OnGuiCommandAsync(command, arguments);
        }

        Part<TextBlock>("Body").Text = "";
        return Task.FromResult<string?>(null);
    }
}
```

`Notes\Gui\NotesPanel.xaml`

```xml
<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Padding="6">
  <TextBlock x:Name="Body" TextWrapping="Wrap" IsTextSelectionEnabled="True" />
</Grid>
```

Then register it and the panel appears in View > Panels. Read the panel's status line if it doesn't.

Things to know:

- `Name` in the commands is the log file's name and **should equal the `[Panel]` id of the package's main panel**: that
  is how a panel-only command finds the open window.
- A panel id must be a string literal in `[Panel("id", ...)]`: the GUI finds ids by reading the sources.
- The Commands part has no host and can't call Core. Work that is a Core named call stays in the view (`Host.CallAsync`).
- Never hand a type of your own to a static cache (a serializer, a shared value). Build JSON from a
  `Dictionary<string, string?>`. See the framework README.

## What the GUI does with a package

| You... | What happens |
|---|---|
| start the GUI | each package is found by its folder; each part whose sources changed since its last build is built, then loaded into its **own collectible load context**; a part with an up-to-date stamp loads without a build |
| save a `.cs`, `.csproj`, `.props`, `.xml` or `.resx` in a package | after 500 ms of quiet, that package's parts are checked (a fingerprint of their sources): a part that really changed is rebuilt and swapped; **only that package's panels reload** |
| save a `.xaml` in a package | that panel's visuals reload in 150 ms; nothing builds |
| break the build | the last good version keeps running; the panel's status line shows the compiler errors |
| change the panel interface or the framework | the packages can't build against it until the GUI is rebuilt and restarted (the panel says so); View > Panels > Rebuild and restart GUI |
| run a command (from the panel, an exe or a script) | one line is appended to `%AppData%\WonOS\panels\logs\<name>.jsonl`; the panel's **output pane** shows it |
| View > Panels > Rebuild panels | rebuilds every part of every package, whether or not it changed |

A package's panel wins over a panel of the same `[Panel]` id in a registered panels project.

**Never `dotnet build` a package yourself while the GUI is running**: the GUI rebuilds the same `obj\` on every save and
the loser fails with CS2012. With the GUI closed, pass the root: `-p:WonOSGuiRoot=<this WonOS.GUI folder>`.

## Running a package from a terminal

Its exe is built by the GUI into `<package>\Commands\bin\Debug\net10.0\`:

```powershell
.\WonOS.Panel.Notes.exe                       # lists the commands
.\WonOS.Panel.Notes.exe help list             # one command's flags
.\WonOS.Panel.Notes.exe list --path=C:\work
```

Exit code 0 is ok, 1 failed, 2 rejected (a wrong call), 3 not delivered (a panel-only command with no panel window to
send it to). The result is also in the log, with who asked (`exe`, `gui`, `terminal`, `script`).
