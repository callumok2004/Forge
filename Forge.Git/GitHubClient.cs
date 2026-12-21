using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Forge.Git;

public sealed class GitHubException(string message, HttpStatusCode status) : Exception(message)
{
	public HttpStatusCode Status { get; } = status;
}

public sealed class GitHubClient
{
	private const string Api = "https://api.github.com";
	private const string Raw = "https://raw.githubusercontent.com";

	private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan SilentTimeout = TimeSpan.FromSeconds(20);
	private static readonly HttpClient Http = Create();

	private readonly SemaphoreSlim _gate = new(1, 1);

	private volatile string? _token;
	private volatile bool _unavailable;

	public string? Account { get; set; }

	private static HttpClient Create() {
		HttpClient client = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(60) };
		client.DefaultRequestHeaders.UserAgent.ParseAdd("Forge");
		return client;
	}

	public async Task<string?> SignInAsync(CancellationToken cancellation) {
		for (int attempt = 0; ; attempt++) {
			string? credential = await CredentialAsync("fill", Query(null), interactive: true, cancellation).ConfigureAwait(false);

			if (credential is null || Password(credential) is not { } token) return null;

			_token = token;

			try {
				using JsonDocument user = await JsonAsync("/user", cancellation).ConfigureAwait(false);
				await CredentialAsync("approve", credential + "\n", interactive: false, cancellation).ConfigureAwait(false);
				_unavailable = false;
				return Account = user.RootElement.GetProperty("login").GetString();
			}
			catch (GitHubException exception) when (exception.Status == HttpStatusCode.Unauthorized && attempt == 0) {
				await CredentialAsync("reject", credential + "\n", interactive: false, cancellation).ConfigureAwait(false);
			}
			catch {
				_token = null;
				throw;
			}
		}
	}

	public void SignOut() {
		_token = null;
		Account = null;
	}

	private async Task<string?> TokenAsync(CancellationToken cancellation) {
		if (_token is { } known) return known;
		if (_unavailable || Account is not { } account) return null;

		await _gate.WaitAsync(cancellation).ConfigureAwait(false);

		try {
			if (_token is null && !_unavailable) {
				_token = await CredentialAsync("fill", Query(account), interactive: false, cancellation).ConfigureAwait(false) is { } credential ? Password(credential) : null;
				_unavailable = _token is null;
			}

			return _token;
		}
		finally {
			_gate.Release();
		}
	}

	private static string Query(string? account) => $"protocol=https\nhost=github.com\n{(account is null ? string.Empty : $"username={account}\n")}\n";

	private static async Task<string?> CredentialAsync(string operation, string input, bool interactive, CancellationToken cancellation) {
		ProcessStartInfo start = new("git") {
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardInputEncoding = new UTF8Encoding(false),
			ArgumentList = { "-c", "core.askPass=", "credential", operation },
		};

		start.Environment["GIT_TERMINAL_PROMPT"] = "0";
		start.Environment["GIT_ASKPASS"] = string.Empty;
		start.Environment["SSH_ASKPASS"] = string.Empty;
		start.Environment["GCM_INTERACTIVE"] = interactive ? "auto" : "never";

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
		timeout.CancelAfter(interactive ? SignInTimeout : SilentTimeout);

		Process? process = null;

		try {
			process = Process.Start(start);

			if (process is null) return null;

			Task error = process.StandardError.ReadToEndAsync(timeout.Token);
			await process.StandardInput.WriteAsync(input).ConfigureAwait(false);
			process.StandardInput.Close();

			string output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
			await error.ConfigureAwait(false);
			await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

			return process.ExitCode == 0 ? output : null;
		}
		catch (OperationCanceledException) {
			try {
				process?.Kill(entireProcessTree: true);
			}
			catch (InvalidOperationException) {
			}

			return null;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException) {
			return null;
		}
		finally {
			process?.Dispose();
		}
	}

	private static string? Password(ReadOnlySpan<char> output) {
		foreach (ReadOnlySpan<char> line in output.EnumerateLines())
			if (line.StartsWith("password=")) return new string(line["password=".Length..]);

		return null;
	}

	public async Task<JsonDocument> JsonAsync(string path, CancellationToken cancellation = default) {
		using HttpResponseMessage response = await SendAsync(Api + path, "application/vnd.github+json", cancellation).ConfigureAwait(false);
		await using Stream stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
		return await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
	}

	public async Task<string> DiffAsync(string path, CancellationToken cancellation = default) {
		using HttpResponseMessage response = await SendAsync(Api + path, "application/vnd.github.diff", cancellation).ConfigureAwait(false);
		return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
	}

	public async Task<string?> ContentAsync(string owner, string repository, string reference, string path, CancellationToken cancellation = default) {
		string encoded = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
		string address = await TokenAsync(cancellation).ConfigureAwait(false) is null ? $"{Raw}/{owner}/{repository}/{Uri.EscapeDataString(reference)}/{encoded}" : $"{Api}/repos/{owner}/{repository}/contents/{encoded}?ref={Uri.EscapeDataString(reference)}";

		try {
			using HttpResponseMessage response = await SendAsync(address, "application/vnd.github.raw", cancellation).ConfigureAwait(false);
			return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
		}
		catch (GitHubException exception) when (exception.Status == HttpStatusCode.NotFound) {
			return null;
		}
	}

	private async Task<HttpResponseMessage> SendAsync(string address, string accept, CancellationToken cancellation) {
		using HttpRequestMessage request = new(HttpMethod.Get, address);
		request.Headers.Accept.ParseAdd(accept);
		request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

		if (await TokenAsync(cancellation).ConfigureAwait(false) is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

		HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);

		if (response.IsSuccessStatusCode) return response;

		using (response) {
			bool limited = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests && response.Headers.TryGetValues("x-ratelimit-remaining", out IEnumerable<string>? remaining) && remaining.FirstOrDefault() == "0";

			if (response.StatusCode == HttpStatusCode.Unauthorized) {
				_token = null;
				_unavailable = true;
			}

			throw new GitHubException(response.StatusCode switch {
				HttpStatusCode.NotFound => Account is null ? "Not found. If this is a private repository, sign in to GitHub first." : "Not found. If this is a private repository, check that the signed in GitHub account can see it.",
				HttpStatusCode.Unauthorized => "GitHub rejected the saved sign-in. Sign in again.",
				_ when limited => "GitHub rate limit reached. Signing in raises the limit.",
				_ => $"GitHub returned {(int)response.StatusCode} {response.ReasonPhrase}.",
			}, response.StatusCode);
		}
	}
}
