using System.Diagnostics;
using System.Runtime.ExceptionServices;

using Forge.Common.Commands;
using Forge.Common.UI;
using Forge.Core;
using Forge.Core.Native;
using Forge.UI;

namespace Forge.Shell;

internal sealed class UnexpectedErrors(Workbench workbench, Action<Action> post)
{
	private const int StormLimit = 40;
	private static readonly TimeSpan StormWindow = TimeSpan.FromSeconds(5);

	private static bool _failing;

	private readonly HashSet<string> _reported = [];
	private readonly int _uiThread = Environment.CurrentManagedThreadId;

	private long _windowStart;
	private int _recent;

	public static string LogPath => Path.Combine(UserData.Directory, "logs", "forge-crash.log");

	public void Attach() {
		AppWindow.ErrorHandler = Survive;

		ExceptionHandling.SetUnhandledExceptionHandler(exception => {
			if (Environment.CurrentManagedThreadId == _uiThread) return false;

			post(() => Survive(exception));
			return true;
		});

		TaskScheduler.UnobservedTaskException += (_, e) => {
			e.SetObserved();

			if (e.Exception.InnerExceptions.All(static inner => inner is OperationCanceledException or IOException or ObjectDisposedException)) return;

			string report = e.Exception.ToString();
			post(() => {
				if (_reported.Add(report)) workbench.Panel.Output.Append($"Background task failed: {report}", OutputLevel.Error);
			});
		};
	}

	public bool Survive(Exception exception) {
		if (_windowStart == 0 || Stopwatch.GetElapsedTime(_windowStart) > StormWindow) {
			_windowStart = Stopwatch.GetTimestamp();
			_recent = 0;
		}

		if (++_recent > StormLimit) return false;

		string report = exception.ToString();

		if (!_reported.Add(report)) return true;

		Record(report);
		workbench.Panel.Output.Append($"Unexpected error: {report}", OutputLevel.Error);
		workbench.Notifications.Show(MessageSeverity.Error, $"Something went wrong, but Forge is still running. {exception.GetType().Name}: {exception.Message}", ["Open Log"], _ => workbench.OpenFile(LogPath));
		return true;
	}

	public static void ReportFatal(Exception exception) {
		if (_failing) return;

		_failing = true;

		string report = exception.ToString();
		Record(report);
		Win32.MessageBox(0, report, "Forge failed", Win32.MbIconError);
	}

	private static void Record(string report) {
		try {
			Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
			File.AppendAllText(LogPath, $"{DateTime.Now:O}{Environment.NewLine}{report}{Environment.NewLine}{Environment.NewLine}");
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
		}
	}
}
