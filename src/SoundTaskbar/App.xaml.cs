using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using SoundTaskbar.Composition;
using SoundTaskbar.Services;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar;

public partial class App : Application
{
	private Mutex? _singleInstance;
	private AppComposition? _composition;

	public App()
	{
		DispatcherUnhandledException += OnDispatcherUnhandledException;
	}

	protected override void OnStartup(StartupEventArgs e)
	{
		// Autostart + manual launch must not stack two widgets on the taskbar.
		_singleInstance = new Mutex(initiallyOwned: true, @"Local\SoundTaskbar.SingleInstance", out var createdNew);
		if (!createdNew)
		{
			_singleInstance.Dispose();
			_singleInstance = null;
			Shutdown();
			return;
		}

		try
		{
			StartupService.EnsureDefault();
		}
		catch
		{
		}

		base.OnStartup(e);

		_composition = AppComposition.Bootstrap();
		var viewModel = new MediaViewModel(
			_composition.MediaSessions,
			_composition.AppVolume,
			_composition.Lyrics,
			_composition.DiscordVoice);
		MainWindow = new MainWindow(viewModel);
		MainWindow.Show();
	}

	protected override void OnExit(ExitEventArgs e)
	{
		_composition?.Dispose();
		_composition = null;
		ReleaseSingleInstance();
		base.OnExit(e);
	}

	/// <summary>
	/// Spawn a fresh process after this one fully exits (mutex must be gone first).
	/// Starting immediately races the single-instance mutex and the new process exits.
	/// </summary>
	public static void Restart()
	{
		var exe = Environment.ProcessPath;
		if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
		{
			try
			{
				// Delay until after Shutdown/OnExit release the Local\SoundTaskbar mutex.
				Process.Start(new ProcessStartInfo
				{
					FileName = "cmd.exe",
					Arguments = "/C timeout /T 1 /NOBREAK >nul & start \"\" \"" + exe + "\"",
					UseShellExecute = false,
					CreateNoWindow = true,
					WindowStyle = ProcessWindowStyle.Hidden,
					WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory
				});
			}
			catch (Exception ex)
			{
				try
				{
					var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar");
					Directory.CreateDirectory(dir);
					File.AppendAllText(Path.Combine(dir, "errors.log"), $"[{DateTime.Now:O}] Restart failed: {ex}{Environment.NewLine}");
				}
				catch
				{
				}
			}
		}

		Current.Shutdown();
	}

	private void ReleaseSingleInstance()
	{
		if (_singleInstance is null)
		{
			return;
		}

		try
		{
			_singleInstance.ReleaseMutex();
		}
		catch
		{
		}

		_singleInstance.Dispose();
		_singleInstance = null;
	}

	private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		try
		{
			var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar");
			Directory.CreateDirectory(dir);
			File.AppendAllText(Path.Combine(dir, "errors.log"), $"[{DateTime.Now:O}] {e.Exception}{Environment.NewLine}");
		}
		catch
		{
		}

		e.Handled = true;
	}
}
