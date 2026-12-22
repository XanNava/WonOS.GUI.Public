using WonOS.Shared.Routing;

namespace WonOS.Gui;

// This GUI among the WonOS that run at once. At start (Program.Main) it claims a name in %AppData%\WonOS\instances - the name
// in WONOS_INSTANCE, else "main", with "-2", "-3"... when a running one already has it - and every Shell it starts is given the
// same name (Gui.ShellSession), so the front doors (Shared.Router.*.cs) can forward a request to the GUI and its Shells by the
// name in its X-WonOS-Instance header. The entry goes when the GUI ends; if it crashes, the next one that looks sees the
// process is gone and deletes it.
internal static class GuiInstance {
	private static InstanceLease? lease;

	public static InstanceRegistry Registry { get; } = new();

	// Before Claim (or when the list can't be written): the name this process was asked for.
	public static string Name => lease?.Name ?? RouterNames.Wanted();

	public static void Claim() {
		try {
			lease = Registry.Claim(RouterNames.Wanted());
			Environment.SetEnvironmentVariable(RouterNames.Variable, lease.Name);
			AppDomain.CurrentDomain.ProcessExit += (_, _) => lease?.Dispose();
		}
		catch (IOException) {
			// No list to write to: the GUI still runs, under the name it was asked for, and nothing can reach it through a front door.
		}
		catch (UnauthorizedAccessException) {
		}
	}
}
