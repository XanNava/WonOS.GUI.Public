using System.Collections.Concurrent;
using System.Reflection;

using WonOS.Gui.Panels;
using WonOS.Panels.Commands;

namespace WonOS.Gui;

internal sealed record PackageReport(string Id, string State, string? Loaded, string Disk, int Generation, bool Building, string? Error);

// Panel packages (a <Name> folder holding Commands and Gui projects): each part builds and loads on its own, so a save
// reloads only the panel it belongs to. PackageVersions says which parts are out of date. They come from
// WonOS.GUI\Panels and from the registration folder, which is how a package kept anywhere else is added.
internal sealed class PackageCatalog : IDisposable {
	private static readonly string[] SourceExtensions = [".cs", ".csproj", ".props", ".xml", ".resx"];

	// Overrides the registration folder (a test copy, a second setup).
	public const string RegisterVariable = "WONOS_PACKAGES";

	private readonly string? folder;
	private readonly string register;
	private readonly string? abstractions;
	private readonly string? framework;
	private readonly SemaphoreSlim gate;
	private readonly Func<bool> interfaceChanged;
	private readonly PackageVersions versions = new();
	private readonly FilePanelActionLog actionLog = new(FilePanelActionLog.DefaultFolder);
	private readonly DotnetBuilder builder;
	private readonly ConcurrentDictionary<string, Package> packages = new(StringComparer.OrdinalIgnoreCase);
	private readonly ConcurrentDictionary<string, int> xamlVersions = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<HotPanel> instances = [];
	private readonly object instancesLock = new();
	private readonly Dictionary<string, FileSystemWatcher> watchers = new(StringComparer.OrdinalIgnoreCase);
	private int registrationVersion;
	private PanelLogTail? tail;
	private bool disposed;

	public PackageCatalog(string? packagesFolder, string? abstractionsFolder, string? frameworkFolder, SemaphoreSlim buildGate, Func<bool> interfaceChanged) {
		folder = packagesFolder is not null && Directory.Exists(packagesFolder) ? packagesFolder : null;
		abstractions = abstractionsFolder;
		framework = frameworkFolder is not null && Directory.Exists(frameworkFolder) ? frameworkFolder : null;
		gate = buildGate;
		this.interfaceChanged = interfaceChanged;
		register = RegisterFolder;

		// A package outside this solution can't use a relative path to what it builds against: it says
		// $(WonOSGuiRoot), which MSBuild reads from the build's environment.
		var root = abstractionsFolder is null ? null : Path.GetDirectoryName(abstractionsFolder);
		builder = new(start => {
			DotnetBuild.CleanEnvironment(start);

			if (root is not null) {
				start.Environment["WonOSGuiRoot"] = root;
			}
		});
	}

	public static string RegisterFolder {
		get {
			var overridden = Environment.GetEnvironmentVariable(RegisterVariable);

			return Path.TrimEndingDirectorySeparator(Path.GetFullPath(!string.IsNullOrWhiteSpace(overridden)
				? overridden
				: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WonOS", "packages")));
		}
	}

	public IReadOnlyList<HotPanelInfo> Panels { get; private set; } = [];

	public event Action<IReadOnlyCollection<string>>? PanelsChanged;

	public event Action? StatusChanged;

	public event Action<string>? XamlChanged;

	public event Action<PanelActionRecord>? ActionLogged;

	public bool Owns(string panelId) {
		return PackageOf(panelId) is not null;
	}

	public bool BuildingFor(string panelId) {
		return PackageOf(panelId) is { } package && (package.Loading || package.Building > 0);
	}

	public string? ErrorFor(string panelId) {
		return PackageOf(panelId) is { } package ? package.GuiError ?? package.CommandsError : null;
	}

	public string? ResolveVisual(string panelId, string relative) {
		return PackageOf(panelId)?.Layout.GuiFolder is { } guiFolder ? Path.GetFullPath(Path.Combine(guiFolder, relative)) : null;
	}

	public bool OwnsAction(string panelId, PanelActionRecord record) {
		return PackageOf(panelId) is { } package
			&& (string.Equals(record.Panel, package.Layout.Name, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(record.Panel, package.Commands?.App.Name, StringComparison.OrdinalIgnoreCase));
	}

	public IPanelCommands? CommandsFor(string panelId) {
		return PackageOf(panelId) is { Layout.CommandsProject: not null } ? new PanelCommandsApi(this, panelId) : null;
	}

	public string? WeaveSummaryFor(string panelId) {
		return PackageOf(panelId)?.Weave;
	}

	public IReadOnlyList<PackageReport> Report() {
		var reports = new List<PackageReport>();

		foreach (var package in packages.Values.OrderBy(package => package.Layout.Name, StringComparer.OrdinalIgnoreCase)) {
			foreach (var part in new[] { PackagePart.Commands, PackagePart.Gui }) {
				if (package.Layout.ProjectOf(part) is null) {
					continue;
				}

				var status = versions.Check(SourceOf(package.Layout, part));
				reports.Add(new PackageReport(status.Id, status.State.ToString(), status.Loaded, status.Disk, status.Generation, package.Building > 0, part == PackagePart.Gui ? package.GuiError : package.CommandsError));
			}
		}

		return reports;
	}

	public void Register(HotPanel panel) {
		lock (instancesLock) {
			if (!instances.Contains(panel)) {
				instances.Add(panel);
			}
		}
	}

	public void Unregister(HotPanel panel) {
		lock (instancesLock) {
			instances.Remove(panel);
		}
	}

	public void Start() {
		try {
			Directory.CreateDirectory(register);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			Diagnostics.Report("Making the panel package folder", exception, quiet: true);
		}

		foreach (var layout in Find()) {
			packages[layout.Name] = new Package(layout) { Loading = true };
		}

		Watch();

		try {
			tail = new PanelLogTail(FilePanelActionLog.DefaultFolder);
			tail.Appended += record => UiThread.Post(() => ActionLogged?.Invoke(record));
			tail.Start();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			Diagnostics.Report("Watching the panel action logs", exception, quiet: true);
		}

		foreach (var name in packages.Keys.ToList()) {
			RefreshAsync(name).Forget($"Loading the {name} panel package");
		}
	}

	public async Task RefreshAllAsync(bool force) {
		var names = Find().Select(layout => layout.Name).Concat(packages.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

		foreach (var name in names) {
			await RefreshAsync(name, force);
		}
	}

	public async Task RefreshAsync(string name, bool force = false) {
		if (disposed) {
			return;
		}

		await gate.WaitAsync();

		try {
			var layout = Find().FirstOrDefault(found => string.Equals(found.Name, name, StringComparison.OrdinalIgnoreCase));

			if (layout is null) {
				await DropAsync(name);
				return;
			}

			var package = packages.GetOrAdd(layout.Name, _ => new Package(layout) { Loading = true });
			package.Layout = layout;

			foreach (var part in new[] { PackagePart.Commands, PackagePart.Gui }) {
				if (layout.ProjectOf(part) is not null) {
					await RefreshPartAsync(package, part, force);
				}
			}
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			Diagnostics.Report($"Loading the {name} panel package", exception, quiet: true);
		}
		finally {
			gate.Release();

			if (packages.TryGetValue(name, out var finished)) {
				finished.Loading = false;
			}

			UiThread.Post(() => StatusChanged?.Invoke());
		}
	}

	private async Task RefreshPartAsync(Package package, PackagePart part, bool force) {
		var layout = package.Layout;
		var source = SourceOf(layout, part);
		var status = await Task.Run(() => versions.Check(source));

		if (!force && status.State == PackageState.Current) {
			return;
		}

		var output = layout.OutputOf(part)!;
		var key = $"{status.Disk}@{DependencyTag(part)}";

		if (force || PackageStamp.Read(layout, part)?.Fingerprint != key || !File.Exists(output)) {
			if (part == PackagePart.Gui && interfaceChanged()) {
				await OnUi(() => SetError(package, part, $"The shared panel interface changed after the GUI started. The GUI has to be rebuilt and restarted before {layout.Name} can build against it - View > Panels > Rebuild and restart GUI."));
				return;
			}

			await OnUi(() => {
				package.Building++;
				SetError(package, part, null);
			});

			BuildOutcome outcome;

			try {
				if (await EnsureDependencyAsync(part) is { } blocked) {
					await OnUi(() => SetError(package, part, blocked));
					return;
				}

				outcome = await builder.BuildAsync(layout.ProjectOf(part)!, part == PackagePart.Gui ? PackageLayout.GuiFramework : PackageLayout.CommandsFramework);
			}
			finally {
				await OnUi(() => package.Building--);
			}

			if (!outcome.Succeeded) {
				var running = part == PackagePart.Gui ? package.Panels.Count > 0 : package.Commands is not null;
				await OnUi(() => SetError(package, part, $"{layout.Name} {part.ToString().ToLowerInvariant()} package failed to build{(running ? " - the last good version is still running" : "")}.\n{outcome.Errors}"));
				return;
			}

			PackageStamp.Write(layout, part, key);
		}

		await LoadPartAsync(package, part, output, status.Disk);
	}

	private async Task LoadPartAsync(Package package, PackagePart part, string output, string fingerprint) {
		var id = package.Layout.IdOf(part);

		try {
			if (part == PackagePart.Commands) {
				var loaded = await Task.Run(() => CommandAppLoader.Load(output));
				loaded.App.Use(actionLog, new DelegateGuiChannel(DeliverAsync));
				loaded.App.Logged += OnLogged;

				await OnUi(() => {
					var previous = package.Commands;
					package.Commands = loaded;
					SetError(package, part, null);
					versions.Loaded(id, fingerprint);

					if (previous is not null) {
						previous.App.Logged -= OnLogged;
						previous.Context.Unload();
					} else if (package.Panels.Count > 0) {
						PanelsChanged?.Invoke(package.Panels.Select(panel => panel.Id).ToList());
					}
				});

				return;
			}

			var guiFolder = package.Layout.GuiFolder!;
			var outputFolder = Path.GetDirectoryName(output)!;
			string? weave = null;
			var context = new PackageLoadContext(outputFolder, (bytes, symbols) => Weave(bytes, symbols, outputFolder, out weave));
			List<HotPanelInfo> panels;

			try {
				var assembly = context.LoadEntry(output);

				panels = assembly.GetTypes()
					.Where(type => !type.IsAbstract && typeof(PanelLogic).IsAssignableFrom(type))
					.Select(type => (Type: type, Attribute: type.GetCustomAttribute<PanelAttribute>()))
					.Where(found => found.Attribute is not null)
					.Select(found => new HotPanelInfo(
						found.Attribute!.Id,
						found.Attribute.Title,
						Path.GetFullPath(Path.Combine(guiFolder, found.Attribute.Xaml)),
						found.Type,
						found.Attribute.IsTool,
						found.Attribute.Dock,
						found.Attribute.Below,
						found.Attribute.Listed,
						(found.Attribute.Documents ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries),
						found.Attribute.Icon,
						found.Attribute.Group))
					.ToList();
			}
			catch {
				context.Unload();
				throw;
			}

			await OnUi(() => {
				var previous = package.GuiContext;
				var changed = package.Panels.Select(panel => panel.Id).Concat(panels.Select(panel => panel.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
				package.GuiContext = context;
				package.Panels = panels;
				package.Weave = weave;
				SetError(package, part, null);
				versions.Loaded(id, fingerprint);
				Panels = packages.Values.SelectMany(each => each.Panels).OrderBy(panel => panel.Id, StringComparer.OrdinalIgnoreCase).ToList();
				PanelsChanged?.Invoke(changed);
				previous?.Unload();
			});
		}
		catch (Exception exception) when (exception is IOException or BadImageFormatException or ReflectionTypeLoadException or FileLoadException or TypeLoadException or InvalidOperationException) {
			await OnUi(() => SetError(package, part, $"Couldn't load the {package.Layout.Name} {part.ToString().ToLowerInvariant()} package: {exception.Message}"));
		}
	}

	private async Task DropAsync(string name) {
		if (!packages.TryRemove(name, out var package)) {
			return;
		}

		await OnUi(() => {
			var ids = package.Panels.Select(panel => panel.Id).ToList();
			package.Panels = [];
			Panels = packages.Values.SelectMany(each => each.Panels).OrderBy(panel => panel.Id, StringComparer.OrdinalIgnoreCase).ToList();
			versions.Unloaded(package.Layout.IdOf(PackagePart.Gui));
			versions.Unloaded(package.Layout.IdOf(PackagePart.Commands));
			PanelsChanged?.Invoke(ids);

			if (package.Commands is { } commands) {
				commands.App.Logged -= OnLogged;
				commands.Context.Unload();
			}

			package.GuiContext?.Unload();
		});
	}

	public async Task<PanelCommandOutput> RunAsync(string panelId, string? line, IReadOnlyList<string>? arguments, CancellationToken cancellationToken) {
		if (PackageOf(panelId)?.Commands is not { } loaded) {
			return new PanelCommandOutput(1, "The panel's commands aren't loaded yet.");
		}

		var result = await Task.Run(() => arguments is not null
			? loaded.App.RunAsync(arguments, CommandOrigin.Gui, cancellationToken)
			: loaded.App.RunAsync(line ?? "", CommandOrigin.Gui, cancellationToken), cancellationToken);

		return new PanelCommandOutput(result.ExitCode, result.Text ?? "");
	}

	private Task<GuiDelivery> DeliverAsync(GuiCommand command, CancellationToken cancellationToken) {
		var done = new TaskCompletionSource<GuiDelivery>(TaskCreationOptions.RunContinuationsAsynchronously);

		UiThread.Post(async () => {
			HotPanel? target;

			lock (instancesLock) {
				var owner = packages.Values.FirstOrDefault(package => string.Equals(package.Commands?.App.Name, command.Panel, StringComparison.OrdinalIgnoreCase));

				target = instances.FirstOrDefault(panel => string.Equals(panel.Id, command.Panel, StringComparison.OrdinalIgnoreCase))
					?? instances.FirstOrDefault(panel => owner is not null && PackageOf(panel.Id) == owner);
			}

			if (target is null) {
				done.TrySetResult(new GuiDelivery(false, Reason: $"The {command.Panel} panel isn't open."));
				return;
			}

			try {
				done.TrySetResult(new GuiDelivery(true, await target.DeliverAsync(command.Command, command.Arguments)));
			}
			catch (Exception exception) when (exception is not OutOfMemoryException) {
				var cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
				done.TrySetResult(new GuiDelivery(false, Reason: cause.Message));
			}
		});

		return done.Task;
	}

	private void OnLogged(PanelActionRecord record) {
		UiThread.Post(() => ActionLogged?.Invoke(record));
	}

	public void Dispose() {
		disposed = true;

		lock (watchers) {
			foreach (var watcher in watchers.Values) {
				watcher.Dispose();
			}

			watchers.Clear();
		}

		tail?.Dispose();
	}

	private IReadOnlyList<PackageLayout> Find() {
		return PackageDiscovery.Find(folder, register);
	}

	// One watcher for each place packages can be: the two folders, and whatever the registrations point at.
	private void Watch() {
		var wanted = new HashSet<string>(PackageDiscovery.RegisteredPaths(register), StringComparer.OrdinalIgnoreCase) { register };

		if (folder is not null) {
			wanted.Add(folder);
		}

		lock (watchers) {
			if (disposed) {
				return;
			}

			foreach (var gone in watchers.Keys.Where(path => !wanted.Contains(path) || !Directory.Exists(path)).ToList()) {
				watchers[gone].Dispose();
				watchers.Remove(gone);
			}

			foreach (var path in wanted.Where(path => !watchers.ContainsKey(path) && Directory.Exists(path))) {
				var watcher = new FileSystemWatcher(path) {
					IncludeSubdirectories = true,
					NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.CreationTime
				};

				watcher.Changed += OnFileEvent;
				watcher.Created += OnFileEvent;
				watcher.Renamed += OnFileEvent;
				watcher.Deleted += OnFileEvent;
				watcher.EnableRaisingEvents = true;
				watchers[path] = watcher;
			}
		}
	}

	private void OnFileEvent(object sender, FileSystemEventArgs e) {
		if (disposed) {
			return;
		}

		var root = ((FileSystemWatcher)sender).Path;
		var parts = Path.GetRelativePath(root, e.FullPath).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

		if (parts.Any(IsOutputFolder)) {
			return;
		}

		var extension = Path.GetExtension(e.FullPath);
		var topLevel = parts.Length == 1 && (string.Equals(root, register, StringComparison.OrdinalIgnoreCase) || string.Equals(root, folder, StringComparison.OrdinalIgnoreCase));

		// A registration was written or removed, or a whole folder arrived or left: look everywhere again.
		if (topLevel && (e.ChangeType != WatcherChangeTypes.Changed || extension.Equals(PackageDiscovery.RegistrationExtension, StringComparison.OrdinalIgnoreCase))) {
			RegistrationSavedAsync().Forget("Looking for panel packages");
			return;
		}

		if (extension.Equals(".xaml", StringComparison.OrdinalIgnoreCase)) {
			XamlSavedAsync(e.FullPath).Forget("Reloading panel visuals");
		} else if (SourceExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) && PackageNameAt(root, e.FullPath, parts) is { } name) {
			SourceSavedAsync(name).Forget($"Rebuilding the {name} panel package");
		}
	}

	private string? PackageNameAt(string root, string path, string[] parts) {
		var known = packages.Values.FirstOrDefault(package => package.Layout.Folder.Length > 0
			&& path.StartsWith(Path.TrimEndingDirectorySeparator(package.Layout.Folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

		if (known is not null) {
			return known.Layout.Name;
		}

		return PackageDiscovery.At(root) is { } only ? only.Name : parts.Length > 1 ? parts[0] : null;
	}

	private async Task RegistrationSavedAsync() {
		var version = Interlocked.Increment(ref registrationVersion);
		await Task.Delay(500);

		if (version == Volatile.Read(ref registrationVersion)) {
			Watch();
			await RefreshAllAsync(force: false);
		}
	}

	private async Task XamlSavedAsync(string path) {
		var version = xamlVersions.AddOrUpdate(path, 1, (_, current) => current + 1);
		await Task.Delay(150);

		if (xamlVersions.TryGetValue(path, out var latest) && latest == version) {
			UiThread.Post(() => XamlChanged?.Invoke(Path.GetFullPath(path)));
		}
	}

	private async Task SourceSavedAsync(string name) {
		var package = packages.GetOrAdd(name, _ => new Package(new PackageLayout(name, "", null, null, [])));
		var version = Interlocked.Increment(ref package.SourceVersion);
		await Task.Delay(500);

		if (version == Volatile.Read(ref package.SourceVersion)) {
			await RefreshAsync(name);
		}
	}

	private Package? PackageOf(string panelId) {
		foreach (var package in packages.Values) {
			if (package.Panels.Any(panel => string.Equals(panel.Id, panelId, StringComparison.OrdinalIgnoreCase))
				|| package.Layout.PanelIds.Contains(panelId, StringComparer.OrdinalIgnoreCase)) {

				return package;
			}
		}

		return null;
	}

	private PackageSource SourceOf(PackageLayout layout, PackagePart part) {
		var shared = part == PackagePart.Gui ? abstractions : framework;
		return new PackageSource(layout.IdOf(part), layout.FolderOf(part)!, shared is null ? null : [shared]);
	}

	// A package builds against the dll its project reference points at (bin\Debug of the panel interface, or of the command
	// framework), not against the one the GUI runs from when it was started by a restart (gui-builds). That dll is built
	// here when it is missing or older than its sources, unless it is the one this GUI has loaded: that one can only be
	// replaced by restarting. Null when the package can build; else why it can't.
	private async Task<string?> EnsureDependencyAsync(PackagePart part) {
		var (sources, name, targetFramework, loaded, what) = part == PackagePart.Gui
			? (abstractions, "WonOS.Gui.Abstractions", PackageLayout.GuiFramework, typeof(PanelLogic).Assembly, "The shared panel interface")
			: (framework, "WonOS.Panels.Commands", PackageLayout.CommandsFramework, typeof(PanelCommandApp).Assembly, "The panel command framework");

		if (sources is null) {
			return null;
		}

		var output = Path.Combine(sources, "bin", "Debug", targetFramework, name + ".dll");

		var newest = await Task.Run(() => Directory
			.EnumerateFiles(sources, "*.*", SearchOption.AllDirectories)
			.Where(path => !Path.GetRelativePath(sources, path).Split(Path.DirectorySeparatorChar).Any(IsOutputFolder))
			.Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
			.Select(File.GetLastWriteTimeUtc)
			.DefaultIfEmpty()
			.Max());

		if (File.Exists(output) && File.GetLastWriteTimeUtc(output) >= newest) {
			return null;
		}

		if (string.Equals(Path.GetFullPath(output), loaded.Location, StringComparison.OrdinalIgnoreCase)) {
			return $"{what} changed after the GUI started. The GUI has to be rebuilt and restarted before a panel package can build against it - View > Panels > Rebuild and restart GUI.";
		}

		var outcome = await builder.BuildAsync(Path.Combine(sources, name + ".csproj"), targetFramework);
		return outcome.Succeeded ? null : $"Couldn't build {name}, which the panel packages are built against.\n{outcome.Errors}";
	}

	private static string DependencyTag(PackagePart part) {
		var assembly = part == PackagePart.Gui ? typeof(PanelLogic).Assembly : typeof(PanelCommandApp).Assembly;
		return !string.IsNullOrEmpty(assembly.Location) && File.Exists(assembly.Location) ? File.GetLastWriteTimeUtc(assembly.Location).Ticks.ToString("x") : "-";
	}

	private static (byte[] Assembly, byte[]? Symbols) Weave(byte[] bytes, byte[]? symbols, string outputFolder, out string? summary) {
		if (!PanelWeaver.Enabled) {
			summary = "off (no-weave in the GUI's folder)";
			return (bytes, symbols);
		}

		try {
			var woven = PanelWeaver.Weave(bytes, symbols, [outputFolder, AppContext.BaseDirectory]);
			summary = woven.ToString();
			return (woven.Assembly, woven.Symbols);
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			summary = $"not woven: {exception.GetType().Name}: {exception.Message}";
			Diagnostics.Report("Routing a panel package's input through the pipe", exception, quiet: true);
			return (bytes, symbols);
		}
	}

	private static bool IsOutputFolder(string name) {
		return name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase) || name.Equals(".vs", StringComparison.OrdinalIgnoreCase);
	}

	private void SetError(Package package, PackagePart part, string? error) {
		if (part == PackagePart.Gui) {
			package.GuiError = error;
		} else {
			package.CommandsError = error;
		}
	}

	private Task OnUi(Action action) {
		var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		UiThread.Post(() => {
			try {
				action();
				done.SetResult();
			}
			catch (Exception exception) {
				done.SetException(exception);
			}
			finally {
				StatusChanged?.Invoke();
			}
		});

		return done.Task;
	}

	private sealed class Package(PackageLayout layout) {
		public PackageLayout Layout { get; set; } = layout;
		public LoadedCommands? Commands { get; set; }
		public PackageLoadContext? GuiContext { get; set; }
		public IReadOnlyList<HotPanelInfo> Panels { get; set; } = [];
		public string? GuiError { get; set; }
		public string? CommandsError { get; set; }
		public string? Weave { get; set; }
		public bool Loading { get; set; }
		public int Building;
		public int SourceVersion;
	}
}

internal sealed class PanelCommandsApi(PackageCatalog catalog, string panelId) : IPanelCommands {
	public Task<PanelCommandOutput> RunAsync(string line, CancellationToken cancellationToken = default) {
		return catalog.RunAsync(panelId, line, null, cancellationToken);
	}

	public Task<PanelCommandOutput> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) {
		return catalog.RunAsync(panelId, null, arguments, cancellationToken);
	}
}
