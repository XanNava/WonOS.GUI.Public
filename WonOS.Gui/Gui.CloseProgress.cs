using System.Diagnostics;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WonOS.Gui;

// When the GUI started and how it closed, in close.log beside gui.log. Written at once, line by line: when a close
// hangs or the process is ended, the last lines say how far it got. The process id keeps two windows apart (a
// restart's handover has both running).
internal static class CloseLog {
	private const long MaxBytes = 256 * 1024;
	private static readonly object gate = new();

	public static string FilePath => Path.Combine(GuiStore.Folder, "close.log");

	public static void Write(string message) {
		try {
			lock (gate) {
				GuiStore.EnsureFolder();

				if (new FileInfo(FilePath) is { Exists: true, Length: > MaxBytes }) {
					File.Move(FilePath, FilePath + ".old", overwrite: true);
				}

				File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			// Logging must never stop a close.
		}
	}
}

// One close: its steps are logged with how long each took, and move the bar on. A step that fails is logged and the
// close goes on (a window that can't close is worse than a panel that wasn't tidied). UI thread.
internal sealed class CloseRun {
	private readonly Stopwatch total = Stopwatch.StartNew();
	private readonly List<string> running = [];

	public CloseRun(string reason, int steps) {
		Steps = Math.Max(1, steps);
		CloseLog.Write($"closing: {reason} ({Steps} steps)");
	}

	public int Steps { get; }

	public int Finished { get; private set; }

	public TimeSpan Elapsed => total.Elapsed;

	// What is being waited for now: the step that has run longest, and how many others.
	public string Doing => running.Count switch {
		0 => "",
		1 => running[0],
		_ => $"{running[0]} (and {running.Count - 1} more)"
	};

	public event Action? Changed;

	public async Task StepAsync(string name, Func<Task> work) {
		var timer = Stopwatch.StartNew();
		running.Add(name);
		CloseLog.Write($"  {name}…");
		Changed?.Invoke();

		try {
			await work();
			CloseLog.Write($"  {name}: done in {timer.Elapsed.TotalSeconds:0.00} s");
		}
		catch (Exception exception) when (exception is not OutOfMemoryException) {
			CloseLog.Write($"  {name}: failed after {timer.Elapsed.TotalSeconds:0.00} s - {exception.Message}");
			Diagnostics.Report(name, exception, quiet: true);
		}

		running.Remove(name);
		Finished++;
		Changed?.Invoke();
	}

	public Task Step(string name, Action work) {
		return StepAsync(name, () => {
			work();
			return Task.CompletedTask;
		});
	}

	public void Done() {
		CloseLog.Write($"closed in {total.Elapsed.TotalSeconds:0.00} s");
	}
}

// Laid over the whole window while it closes: what is being waited for, a bar over the steps and the time so far.
// It takes the pointer, so nothing under it can be used.
internal sealed class CloseProgress : Grid {
	private readonly CloseRun run;
	private readonly ProgressBar bar = new() { Minimum = 0, Width = 320, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Center };
	private readonly TextBlock doing = new() { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 };
	private readonly TextBlock time = new() { TextAlignment = TextAlignment.Center };
	private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };

	public CloseProgress(CloseRun run, GuiTheme theme) {
		this.run = run;

		// A dimmed sheet over everything: what is under it shows through.
		Background = new SolidColorBrush(ColorHelper.FromArgb(150, 0, 0, 0));
		Canvas.SetZIndex(this, 1000);

		bar.Maximum = run.Steps;
		bar.Foreground = theme.Accent;
		bar.Background = theme.Border;
		doing.Foreground = theme.Muted;
		time.Foreground = theme.Muted;

		var card = new Border {
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			Padding = new Thickness(24, 18, 24, 18),
			CornerRadius = new CornerRadius(8),
			BorderThickness = new Thickness(1),
			BorderBrush = theme.Border,
			Background = theme.Surface,
			Child = new StackPanel {
				Spacing = 10,
				Children = {
					new TextBlock { Text = "Closing WonOS…", Foreground = theme.Text, FontSize = 16, TextAlignment = TextAlignment.Center },
					bar,
					doing,
					time
				}
			}
		};

		Children.Add(card);

		run.Changed += Refresh;
		clock.Tick += (_, _) => time.Text = $"{run.Elapsed.TotalSeconds:0.0} s";
		clock.Start();
		Refresh();
	}

	private void Refresh() {
		bar.Value = run.Finished;
		doing.Text = run.Doing;
		time.Text = $"{run.Elapsed.TotalSeconds:0.0} s";
	}
}
