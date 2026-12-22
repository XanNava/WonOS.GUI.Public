using System.Text.Json;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WonOS.Gui;

// First launch: asks for a user name, keeps it in profile.json beside settings.json, and makes it the terminal
// command that starts WonOS (Gui.LaunchCommand.cs). Shown right after the license notice and before the
// layout is built; "Exit WonOS" closes the app. Once a name is saved nothing is asked again; each later start
// only points the command's launcher at the build that is running. The dialog says plainly that the name is
// the command. The suggested name starts out selected (typing replaces it) and the Save button is drawn in the theme's
// accent colour (left to the dialog's own default it showed dark with a dim label). Set WONOS_SKIP_FIRST_LAUNCH=1 to skip it (scripts and tests that start the GUI).
internal static class FirstLaunch {
	public static string ProfileFile => Path.Combine(GuiStore.Folder, "profile.json");

	// True to go on starting. False: the user chose Exit.
	public static async Task<bool> EnsureAsync(XamlRoot? root, GuiTheme theme) {
		if (Environment.GetEnvironmentVariable("WONOS_SKIP_FIRST_LAUNCH") == "1") {
			return true;
		}

		var profile = Load();

		if (profile is not null) {
			if (Environment.ProcessPath is { } running) {
				LaunchCommand.Refresh(profile.Command, running);
			}

			return true;
		}

		var name = await AskAsync(root, theme);

		if (name is null) {
			return false;
		}

		Save(new Profile { UserName = name, Command = name, CreatedAt = DateTimeOffset.Now });
		var problem = Environment.ProcessPath is { } path
			? LaunchCommand.Create(name, path)
			: "WonOS could not tell where it is installed.";
		await TellAsync(root, name, problem);
		return true;
	}

	private static async Task<string?> AskAsync(XamlRoot? root, GuiTheme theme) {
		var box = new TextBox { PlaceholderText = "for example: sam", MaxLength = LaunchCommand.MaxLength, Text = Suggest() };
		var preview = new TextBlock { FontFamily = new FontFamily("Consolas") };
		var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

		var body = new StackPanel { Spacing = 12 };
		body.Children.Add(new TextBlock { Text = "Choose a user name for WonOS on this computer.", TextWrapping = TextWrapping.Wrap });
		body.Children.Add(box);
		body.Children.Add(preview);
		body.Children.Add(message);
		body.Children.Add(new TextBlock {
			Text = "Note: this name is also the command you type in a terminal to start WonOS. If you choose \"sam\", "
				+ "opening any new terminal and typing  sam  starts WonOS. WonOS puts a small launcher for it in its own "
				+ "folder (%LocalAppData%\\WonOS\\bin) and adds that folder to your user PATH. Nothing else on your computer is changed.",
			TextWrapping = TextWrapping.Wrap,
			Opacity = 0.85
		});

		var dialog = new ContentDialog {
			Title = "Welcome to WonOS",
			Content = body,
			PrimaryButtonText = "Save",
			CloseButtonText = "Exit WonOS",
			PrimaryButtonStyle = AccentStyle(theme),
			DefaultButton = ContentDialogButton.Primary,
			XamlRoot = root
		};

		// The name is already filled in: select all of it, so the first key typed writes over it. Done once the dialog is
		// open (the dialog moves focus to its default button when it opens), and again after the dialog has settled.
		dialog.Opened += (_, _) => {
			box.Focus(FocusState.Programmatic);
			box.SelectAll();
			UiThread.Post(box.SelectAll);
		};

		void Update() {
			var text = box.Text.Trim();
			var error = LaunchCommand.Validate(text);
			var conflict = error is null ? LaunchCommand.FindConflict(text) : null;

			if (conflict is { Blocking: true }) {
				error = $"A program named \"{text}\" already exists ({conflict.Path}). Choose another name.";
			}

			preview.Text = error is null ? $"Terminal command:  {text}" : "Terminal command:  (choose a name)";

			if (error is not null) {
				message.Text = error;
				message.Foreground = new SolidColorBrush(Colors.IndianRed);
			}
			else if (conflict is not null) {
				message.Text = $"This replaces your existing \"{text}\" command ({conflict.Path}) in new terminals.";
				message.Foreground = preview.Foreground;
			}
			else {
				message.Text = "";
			}

			message.Visibility = message.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
			dialog.IsPrimaryButtonEnabled = error is null;
		}

		box.TextChanged += (_, _) => Update();
		Update();

		return await Diagnostics.ShowDialogAsync(dialog) == ContentDialogResult.Primary ? box.Text.Trim() : null;
	}

	// The Save button: the theme's accent colour with a dark label (white on a light theme), drawn the same whatever
	// the dialog's default-button styling does.
	private static Style AccentStyle(GuiTheme theme) {
		var label = new SolidColorBrush(theme.IsDark ? Windows.UI.Color.FromArgb(255, 16, 16, 16) : Colors.White);
		var style = new Style(typeof(Button));
		style.Setters.Add(new Setter(Control.BackgroundProperty, theme.Accent));
		style.Setters.Add(new Setter(Control.BorderBrushProperty, theme.Accent));
		style.Setters.Add(new Setter(Control.ForegroundProperty, label));
		return style;
	}

	private static async Task TellAsync(XamlRoot? root, string name, string? problem) {
		var text = problem is null
			? $"Open a new terminal window and type  {name}  to start WonOS. Terminal windows that are already open will not know the command until you open a new one."
			: $"Your name is saved, but the terminal command could not be created: {problem}\n\nWonOS tries again each time it starts.";

		await Diagnostics.ShowDialogAsync(new ContentDialog {
			Title = problem is null ? "Your command is ready" : "Name saved",
			Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
			CloseButtonText = "OK",
			XamlRoot = root
		});
	}

	// A first guess from the Windows account name, made valid.
	internal static string Suggest() {
		var letters = new string(Environment.UserName.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();

		while (letters.Length > 0 && !char.IsAsciiLetter(letters[0])) {
			letters = letters[1..];
		}

		if (letters.Length > LaunchCommand.MaxLength) {
			letters = letters[..LaunchCommand.MaxLength];
		}

		return LaunchCommand.Validate(letters) is null ? letters : "wonos";
	}

	internal static Profile? Load() {
		try {
			return File.Exists(ProfileFile)
				&& JsonSerializer.Deserialize<Profile>(File.ReadAllText(ProfileFile), GuiStore.JsonOptions) is { Command.Length: > 0 } profile
				? profile
				: null;
		}
		catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
			// Unreadable counts as not set up: ask again.
			return null;
		}
	}

	private static void Save(Profile profile) {
		try {
			GuiStore.EnsureFolder();
			var temporary = ProfileFile + ".tmp";
			File.WriteAllText(temporary, JsonSerializer.Serialize(profile, GuiStore.JsonOptions));
			File.Move(temporary, ProfileFile, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			// Asked again next start, which is better than not saying so.
			Diagnostics.Report("Saving the user name", exception, quiet: true);
		}
	}

	internal sealed class Profile {
		public string UserName { get; set; } = "";

		public string Command { get; set; } = "";

		public DateTimeOffset CreatedAt { get; set; }
	}
}
