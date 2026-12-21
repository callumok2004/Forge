using Forge.Commands;
using Forge.Common.Commands;
using Forge.Common.UI;
using Forge.Core;
using Forge.Git;
using Forge.UI.Controls;

namespace Forge.Shell;

public sealed class GitHubCommands
{
	private readonly Workbench _workbench;
	private readonly GlobalMemory _memory;
	private readonly Action _refresh;
	private readonly GitHubClient _client = new();

	private CancellationTokenSource? _signingIn;

	public GitHubCommands(Workbench workbench, ICommandRegistry registry, GlobalMemory memory, Action refresh) {
		_workbench = workbench;
		_memory = memory;
		_refresh = refresh;
		_client.Account = memory.GitHubAccount;
		workbench.TitleBar.AccountName = memory.GitHubAccount;
		workbench.TitleBar.AccountPressed = OpenAccountMenu;

		registry.Register(new Command("github.signIn", "Sign In", "GitHub", _ => SignIn(null)));
		registry.Register(new Command("github.signOut", "Sign Out", "GitHub", _ => SignOut()));
		registry.Register(new Command("git.viewRemoteDiff", "View Remote Diff...", "Git", _ => PromptRemoteDiff()));
	}

	private void OpenAccountMenu(float x, float y) {
		if (_client.Account is not { } account) {
			SignIn(null);
			return;
		}

		Menu menu = new();
		menu.Add(new MenuItem("View GitHub Profile", null, () => CommitHover.Launch($"https://github.com/{account}")));
		menu.Add(new MenuItem("View Remote Diff...", "git.viewRemoteDiff", PromptRemoteDiff));
		menu.AddSeparator();
		menu.Add(new MenuItem("Sign Out", "github.signOut", SignOut));
		menu.Open(x, y);
	}

	private void SignOut() {
		_client.SignOut();
		SetAccount(null);
	}

	private void SetAccount(string? account) {
		_workbench.TitleBar.AccountName = account;
		_memory.SetGitHubAccount(account);
		_refresh();
	}

	private void Notify(MessageSeverity severity, string message) => _workbench.Post(() => {
		_workbench.Notifications.Show(severity, message, [], null);
		_refresh();
	});

	private void SignIn(Action? then) {
		if (_signingIn is not null) return;

		CancellationTokenSource cancellation = _signingIn = new CancellationTokenSource();
		_workbench.TitleBar.AccountName = "Signing in...";
		_refresh();

		_ = Task.Run(async () => {
			string? account = null;
			string? failure = null;

			try {
				account = await _client.SignInAsync(cancellation.Token);
				failure = account is null ? "GitHub sign-in was cancelled, or Git Credential Manager is not available." : null;
			}
			catch (Exception exception) when (exception is GitHubException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) {
				failure = $"GitHub sign-in failed: {exception.Message}";
			}

			_workbench.Post(() => {
				_signingIn = null;
				cancellation.Dispose();

				if (failure is null) SetAccount(account);
				else {
					_workbench.TitleBar.AccountName = _client.Account;
					_workbench.Notifications.Show(MessageSeverity.Error, failure, [], null);
				}

				_refresh();

				if (failure is null) then?.Invoke();
			});
		});
	}

	private void PromptRemoteDiff() => _workbench.QuickInput.Show(new InputQuickPick("https://github.com/owner/repo/pull/123", "URL of a GitHub commit, pull request, or comparison", string.Empty, url => {
		if (!string.IsNullOrWhiteSpace(url)) ViewRemoteDiff(url);
	}));

	private void ViewRemoteDiff(string url) {
		if (!GitHubReference.TryParse(url, out GitHubReference reference)) {
			Notify(MessageSeverity.Error, "That is not a GitHub commit, pull request, or comparison URL.");
			return;
		}

		IDisposable progress = _workbench.Notifications.ShowProgress("Fetching changes from GitHub...");
		_refresh();

		_ = Task.Run(async () => {
			Action finish;

			try {
				GitHubDiff diff = await GitHubDiff.LoadAsync(_client, reference);
				finish = () => Open(diff);
			}
			catch (GitHubException exception) when (_client.Account is null && exception.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.Unauthorized) {
				finish = () => _workbench.Notifications.Show(MessageSeverity.Error, exception.Message, ["Sign In"], choice => {
					if (choice == 0) SignIn(() => ViewRemoteDiff(url));
				});
			}
			catch (Exception exception) when (exception is GitHubException or HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException or KeyNotFoundException) {
				finish = () => _workbench.Notifications.Show(MessageSeverity.Error, exception.Message, [], null);
			}

			_workbench.Post(() => {
				progress.Dispose();
				finish();
				_refresh();
			});
		});
	}

	private void Open(GitHubDiff diff) {
		if (diff.Changes.Count == 0) {
			_workbench.Notifications.Show(MessageSeverity.Info, "That change does not touch any files.", [], null);
			return;
		}

		bool warned = false;

		diff.Failed = message => _workbench.Post(() => {
			if (warned) return;

			warned = true;
			_workbench.Notifications.Show(MessageSeverity.Warning, message, [], null);
			_refresh();
		});

		_workbench.Views?.OpenEditor($"remoteDiff:{diff.Root}:{diff.From}..{diff.To}", () => new CommitDiffPane(diff.Root, diff.Title, diff.From, diff.To, diff.Changes, path => CommitHover.Launch(diff.AddressOf(Path.GetRelativePath(diff.Root, path).Replace('\\', '/'))), _refresh, diff.Read, () => diff.Patch));
	}
}
