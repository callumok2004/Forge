using System.Diagnostics;
using System.Text.Json.Nodes;

using Forge.Common.Debug;
using Forge.Core;

namespace Forge.Debug;

public sealed class DebugService : IDebug, IDisposable
{
	private readonly BreakpointStore _breakpoints = new();
	private readonly List<string> _watches = [];
	private readonly List<DebugStackFrame> _callStack = [];

	private LaunchConfigurations _launch = new();
	private DebugSession? _session;
	private readonly List<DebugSession> _sessions = [];
	private readonly Dictionary<DebugSession, bool> _noDebug = [];
	private readonly Dictionary<DebugSession, HashSet<string>> _sentPaths = [];
	private string? _selected;
	private int _focusedFrameId = -1;
	private int _sessionCounter;
	private bool _disposed;
	private string? _pendingLaunch;
	private bool _ignoreBreakpointChanges;
	private readonly Dictionary<int, (string Path, int Line)> _adapterBreakpoints = [];
	private readonly Dictionary<int, ProfilePoint> _profilePoints = [];

	public Func<string, ProfilePoint, Task>? ProfilePointHit { get; set; }

	private Action? _stateChanged;

	public event Action<string, string, int>? ProcessStarted;

	public event Action<string, IReadOnlyList<CaughtExceptions>>? ExceptionsCaught;

	public event Action<string>? SessionStarted;

	public event Action<string>? SessionEnded;
	private Action? _modelChanged;
	private Action<DebugOutput>? _output;

	public DebugService() {
		_breakpoints.Changed += () => {
			if (!_ignoreBreakpointChanges) _ = SendBreakpointsAsync();

			_modelChanged?.Invoke();
		};

		_breakpoints.Moved += () => _modelChanged?.Invoke();
	}

	public string WorkspaceFolder { get; private set; } = string.Empty;

	public Func<string, string, string?, IReadOnlyList<string>, Action<int>, bool>? TaskRunner { get; set; }

	public Func<ResolverContext>? ContextProvider { get; set; }

	public Action<DebugReveal>? RevealSource { get; set; }

	public Action? ExceptionCleared { get; set; }

	public DebugSession? Session => _session;

	public void Attach(string workspaceFolder, string breakpointStatePath) {
		WorkspaceFolder = workspaceFolder;
		_breakpoints.Load(Forge.Core.UserData.WorkspaceFile(workspaceFolder, "breakpoints.json"), breakpointStatePath, workspaceFolder);
		ReloadConfigurations();
	}

	public DebugState GetState() => _session?.State ?? DebugState.Inactive;

	public bool IsActive() => _session is not null && _session.State != DebugState.Inactive;

	public IReadOnlyList<DebugConfiguration> GetConfigurations() => _launch.Configurations;

	public IReadOnlyList<DebugCompound> GetCompounds() => _launch.Compounds;

	public string? GetSelectedConfiguration() => _selected;

	public void SelectConfiguration(string name) {
		_selected = name;

		if (Array.Find(Snapshot(), session => session.Configuration.Name == name) is { } running) FocusSession(running.Id);

		_modelChanged?.Invoke();
	}

	public bool IsRunning(string? configuration) => configuration is not null && Array.Exists(Snapshot(), session => session.Configuration.Name == configuration);

	public void SetLaunchOption(string configuration, int index, bool enabled, string? value) {
		if (_launch.Find(configuration) is not { } found || (uint)index >= (uint)found.Options.Count) return;

		if (!LaunchConfigurations.Write(configuration, found.Options[index], enabled, value)) {
			Report($"Could not update the launch option \"{found.Options[index].Label}\".");
			return;
		}

		ReloadConfigurations();
	}

	public void AddLaunchOption(string configuration, string arguments) {
		List<string> args = LaunchConfigurations.SplitArguments(arguments);

		if (args.Count == 0) return;

		if (!LaunchConfigurations.AddOption(WorkspaceFolder, configuration, LaunchConfigurations.JoinArguments(args), args)) {
			Report("Could not add the launch option to .forge/launch.json.");
			return;
		}

		ReloadConfigurations();
	}

	public void RemoveLaunchOption(string configuration, int index) {
		if (_launch.Find(configuration) is not { } found || (uint)index >= (uint)found.Options.Count) return;

		if (!LaunchConfigurations.RemoveOption(configuration, found.Options[index])) {
			Report($"Could not remove the launch option \"{found.Options[index].Label}\".");
			return;
		}

		ReloadConfigurations();
	}

	private static string StackText(IReadOnlyList<DebugStackFrame> frames) {
		System.Text.StringBuilder text = new();

		foreach (DebugStackFrame frame in frames) {
			if (text.Length > 0) text.Append('\n');

			text.Append("   at ").Append(frame.Name);

			if (frame.SourcePath is { Length: > 0 } path) text.Append(" in ").Append(path).Append(":line ").Append(frame.Line);
		}

		return text.ToString();
	}

	public void SetLaunchSetting(string configuration, string key, JsonNode? value) {
		if (!LaunchConfigurations.WriteSetting(WorkspaceFolder, configuration, key, value)) {
			Report($"Could not update \"{key}\" in .forge/launch.json.");
			return;
		}

		ReloadConfigurations();
	}

	public void ReloadConfigurations() {
		_launch = LaunchConfigurations.Load(WorkspaceFolder);

		if (_selected is null || _launch.Find(_selected) is null) {
			_selected = _launch.Configurations.Count > 0 ? _launch.Configurations[0].Name : null;
		}

		_modelChanged?.Invoke();
	}

	public bool StartDebugging(string? configurationName, bool noDebug) {
		if (Snapshot().Length == 0) ReloadConfigurations();

		return StartDebugging(configurationName, noDebug, skipPreLaunch: false);
	}

	private bool StartDebugging(string? configurationName, bool noDebug, bool skipPreLaunch) {
		string? name = configurationName ?? _selected;

		if (Snapshot().FirstOrDefault(running => running.Configuration.Name == name) is { } existing) {
			Report($"\"{name}\" is already running.");
			FocusSession(existing.Id);
			return false;
		}

		if (name is null || _launch.Find(name) is not { } configuration) {
			Report($"No launch configuration named \"{name}\" in launch.json.");
			return false;
		}

		ResolverContext context = ContextProvider?.Invoke() ?? new ResolverContext(WorkspaceFolder);
		DebugConfiguration resolved = LaunchConfigurations.Resolve(configuration, context);

		if (!skipPreLaunch && resolved.PreLaunchTask is { Length: > 0 } preLaunch) {
			if (_pendingLaunch is not null) return false;

			_pendingLaunch = name;

			if (!RunTaskByLabel(preLaunch, resolved.Cwd, exitCode => {
				_pendingLaunch = null;

				if (exitCode != 0) {
					Report($"The preLaunchTask \"{preLaunch}\" exited with code {exitCode}.");
					return;
				}

				StartDebugging(name, noDebug, skipPreLaunch: true);
			})) {
				_pendingLaunch = null;
				return false;
			}

			return false;
		}

		ProcessStartInfo? adapter = ProcessAdapter.Handles(resolved.Type) ? null : DebugAdapters.StartInfoFor(resolved.Type, resolved.Cwd ?? WorkspaceFolder);

		if (adapter is null && !ProcessAdapter.Handles(resolved.Type)) {
			Report(DebugAdapters.For(resolved.Type) is { } missing ? $"The debug adapter for \"{resolved.Type}\" is missing at {missing.FileName}." : $"No extension provides a debug adapter for \"{resolved.Type}\".");
			return false;
		}

		if (noDebug && resolved.Raw is { } raw) raw["noDebug"] = true;

		if (resolved.Raw is { } launch && DebugAdapters.For(resolved.Type) is { } descriptor) {
			foreach ((string key, JsonNode value) in descriptor.LaunchDefaults)
				if (!launch.ContainsKey(key)) launch[key] = value.DeepClone();
		}

		DebugSession session = adapter is null ? new($"session-{++_sessionCounter}", resolved, ProcessAdapter.Connect()) : new($"session-{++_sessionCounter}", resolved, adapter);

		session.StateChanged += state => {
			if (state != DebugState.Stopped) ClearCallStack();

			_stateChanged?.Invoke();
		};

		session.SendBreakpoints = SendBreakpointsAsync;
		session.InterceptStop = body => InterceptProfilePoint(session, body);
		session.Output += value => _output?.Invoke(value with { SessionId = session.Id });
		session.Log += line => _output?.Invoke(new DebugOutput("console", line + "\n", null, 0) { SessionId = session.Id });
		session.ThreadsChanged += () => _modelChanged?.Invoke();
		session.BreakpointChanged += OnBreakpointChanged;
		session.ExceptionsCaught += lines => ExceptionsCaught?.Invoke(session.Id, lines);
		session.ProcessStarted += pid => ProcessStarted?.Invoke(session.Id, resolved.Name, pid);

		session.Stopped += (_, _) => {
			if (!ReferenceEquals(_session, session)) {
				_session = session;
				_selected = session.Configuration.Name;
				ClearCallStack();
			}

			_ = RefreshCallStackAsync(session);
			_stateChanged?.Invoke();
		};

		session.Continued += () => {
			if (!ReferenceEquals(_session, session)) return;

			ClearCallStack();
			_stateChanged?.Invoke();
		};

		session.Terminated += reason => {
			if (reason is { Length: > 0 }) Report(reason, session.Id);

			if (!Remove(session)) return;

			SessionEnded?.Invoke(session.Id);

			if (resolved.PostDebugTask is { Length: > 0 } after) {
				RunTaskByLabel(after, resolved.Cwd, null);
			}

			session.Dispose();

			if (_restart is { } restart && ReferenceEquals(restart.Session, session)) {
				_restart = null;
				StartDebugging(restart.Name, restart.NoDebug);
			}
		};

		session.RunInTerminalRequested += (commandLine, cwd) =>
			TaskRunner?.Invoke(session.Configuration.Name, commandLine, cwd, [], null!);

		lock (_sessions) {
			_sessions.Add(session);
			_noDebug[session] = noDebug;
			_sentPaths[session] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		}

		_session = session;
		_selected = session.Configuration.Name;
		ClearCallStack();

		SessionStarted?.Invoke(session.Id);
		_ = StartSessionAsync(session);
		_stateChanged?.Invoke();
		return true;
	}

	private bool RunTaskByLabel(string label, string? cwd, Action<int>? finished) {
		if (TaskRunner is not { } runner) return false;

		TaskConfigurations tasks = TaskConfigurations.Load(WorkspaceFolder);

		if (tasks.Find(label) is not { } task) {
			Report($"Could not find the task \"{label}\" in tasks.json.");
			return false;
		}

		IReadOnlyList<TaskDefinition> chain = tasks.Chain(task);

		ResolverContext context = ContextProvider?.Invoke() ?? new ResolverContext(WorkspaceFolder);

		for (int i = 0; i < chain.Count; i++) {
			TaskDefinition step = TaskConfigurations.Resolve(chain[i], context);

			if (step.CommandLine is not { Length: > 0 } commandLine) continue;

			bool last = i == chain.Count - 1;

			runner(step.Label, commandLine, step.Cwd ?? cwd ?? WorkspaceFolder, step.ProblemMatchers,
				last && finished is not null ? finished : _ => { });
		}

		return true;
	}

	private void Report(string message, string? sessionId = null) =>
		_output?.Invoke(new DebugOutput("console", message + (char)10, null, 0) { SessionId = sessionId });

	private bool Remove(DebugSession session) {
		DebugSession? fallback;

		lock (_sessions) {
			if (!_sessions.Remove(session)) return false;

			_noDebug.Remove(session);
			_sentPaths.Remove(session);
			fallback = _sessions.Count > 0 ? _sessions[^1] : null;
		}

		if (ReferenceEquals(_session, session)) {
			_session = fallback;
			ClearCallStack();

			if (_session is { State: DebugState.Stopped } next) _ = RefreshCallStackAsync(next);
		}

		_stateChanged?.Invoke();
		return true;
	}

	private DebugSession[] Snapshot() {
		lock (_sessions) return [.. _sessions];
	}

	public IReadOnlyList<DebugSessionInfo> GetSessions() =>
		[.. Snapshot().Select(static session => new DebugSessionInfo(session.Id, session.Configuration.Name, session.State))];

	public string? GetFocusedSession() => _session?.Id;

	public void FocusSession(string id) {
		if (Find(id) is not { } session || ReferenceEquals(_session, session)) return;

		_session = session;
		_selected = session.Configuration.Name;
		ClearCallStack();

		if (session.State == DebugState.Stopped) _ = RefreshCallStackAsync(session);

		_stateChanged?.Invoke();
	}

	private DebugSession? Find(string id) => Array.Find(Snapshot(), session => session.Id == id);

	public Task<DebugVariable?> EvaluateAsync(string sessionId, string expression, string context) {
		if (Find(sessionId) is not { } session) return Task.FromResult<DebugVariable?>(null);

		return session.EvaluateAsync(expression, ReferenceEquals(session, _session) ? GetFocusedFrame()?.Id : null, context, HexDisplay);
	}

	public Task<IReadOnlyList<DebugVariable>> VariablesAsync(string sessionId, int variablesReference) =>
		Find(sessionId)?.VariablesAsync(variablesReference, HexDisplay) ?? Task.FromResult<IReadOnlyList<DebugVariable>>([]);

	public DebugConfiguration? GetSessionConfiguration(string sessionId) => Find(sessionId)?.Configuration;

	public async Task<string?> ApplyUpdatesAsync(string sessionId, JsonArray updates) {
		if (Find(sessionId) is not { } session) return "The debug session has ended.";

		try {
			await session.SendAsync("applyUpdates", new JsonObject { ["updates"] = updates }).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is DapException or OperationCanceledException or IOException) {
			return exception.Message;
		}

		if (session.State == DebugState.Stopped && ReferenceEquals(session, _session)) await RefreshCallStackAsync(session, reveal: false).ConfigureAwait(false);

		return null;
	}

	private async Task StartSessionAsync(DebugSession session) {
		if (!await session.StartAsync().ConfigureAwait(false)) return;

		_ignoreBreakpointChanges = true;

		try {
			_breakpoints.SetExceptionFilters(session.Capabilities.ExceptionFilters);
		}
		finally {
			_ignoreBreakpointChanges = false;
		}
	}

	private (DebugSession Session, string Name, bool NoDebug)? _restart;

	public void RestartSession() {
		if (_session is not { } session || _restart is not null) return;

		_restart = (session, session.Configuration.Name, _noDebug.GetValueOrDefault(session));
		_ = RestartAsync(session);
	}

	private async Task RestartAsync(DebugSession session) {
		await session.StopAsync(disconnect: false, suspend: false).ConfigureAwait(false);
		await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

		if (_restart is not { } restart || !ReferenceEquals(restart.Session, session) || Array.IndexOf(Snapshot(), session) < 0) return;

		_restart = null;
		Remove(session);
		SessionEnded?.Invoke(session.Id);
		session.Dispose();
		StartDebugging(restart.Name, restart.NoDebug);
	}

	public void StopSession(bool disconnect, bool suspend) {
		if (_session is not { } session) return;

		_ = session.StopAsync(disconnect, suspend);
	}

	private bool InterceptProfilePoint(DebugSession session, JsonNode? body) {
		if (body?["reason"]?.GetValue<string>() != "breakpoint" || body["hitBreakpointIds"] is not JsonArray hits || hits.Count == 0) return false;

		ProfilePoint action = ProfilePoint.None;

		lock (_adapterBreakpoints) {
			foreach (JsonNode? hit in hits) {
				if (hit is null || !_profilePoints.TryGetValue(hit.GetValue<int>(), out ProfilePoint point)) return false;

				action = point;
			}
		}

		int thread = body["threadId"]?.GetValue<int>() ?? 0;

		_ = Task.Run(async () => {
			try {
				if (ProfilePointHit is { } handler) await handler(session.Id, action).ConfigureAwait(false);
			}
			finally {
				await session.ContinueAsync(thread).ConfigureAwait(false);
			}
		});

		return true;
	}

	public void Continue() => WithThread((session, thread) => session.ContinueAsync(thread));

	public void Pause() => WithThread((session, thread) => session.PauseAsync(thread));

	public void StepOver() => WithThread((session, thread) => session.NextAsync(thread));

	public void StepInto() => WithThread((session, thread) => session.StepInAsync(thread));

	public void StepOut() => WithThread((session, thread) => session.StepOutAsync(thread));

	public void StepBack() => WithThread((session, thread) => session.StepBackAsync(thread));

	public void ReverseContinue() => WithThread((session, thread) => session.ReverseContinueAsync(thread));

	public BreakpointStore Breakpoints => _breakpoints;

	public IReadOnlyList<SourceBreakpoint> GetBreakpoints() => _breakpoints.Source;

	public IReadOnlyList<SourceBreakpoint> GetBreakpointsFor(string path) => _breakpoints.For(path);

	public SourceBreakpoint? FindBreakpoint(string path, int line) => _breakpoints.Find(path, line);

	public Func<string, int, Task<int?>>? BreakpointLocation { get; set; }

	public bool ToggleBreakpoint(string path, int line) {
		if (_breakpoints.Find(path, line) is not null || BreakpointLocation is not { } locate) return _breakpoints.Toggle(path, line);

		_ = PlaceBreakpointAsync(locate, path, line);
		return true;
	}

	private async Task PlaceBreakpointAsync(Func<string, int, Task<int?>> locate, string path, int line) {
		if (await locate(path, line).ConfigureAwait(false) is not { } resolved) {
			Report($"Line {line} is not a valid location for a breakpoint.");
			return;
		}

		if (_breakpoints.Find(path, resolved) is null) _breakpoints.Toggle(path, resolved);
	}

	public void AddBreakpoint(SourceBreakpoint breakpoint) => _breakpoints.Add(breakpoint);

	public void UpdateBreakpoint(string path, int line, string? condition, string? hitCondition,
		string? logMessage) => _breakpoints.Update(path, line, condition, hitCondition, logMessage);

	public void RemoveBreakpoint(string path, int line) => _breakpoints.Remove(path, line);

	public void RemoveAllBreakpoints() => _breakpoints.RemoveAll();

	public void EnableOrDisableBreakpoints(bool enable, string? path, int line) =>
		_breakpoints.SetEnabled(enable, path, line);

	public void SetBreakpointsActivated(bool activated) => _breakpoints.SetActivated(activated);

	public bool AreBreakpointsActivated() => _breakpoints.Activated;

	public IReadOnlyList<FunctionBreakpoint> GetFunctionBreakpoints() => _breakpoints.Functions;

	public void AddFunctionBreakpoint(string name) => _breakpoints.AddFunction(name);

	public void RemoveFunctionBreakpoint(string name) => _breakpoints.RemoveFunction(name);

	public IReadOnlyList<ExceptionBreakpoint> GetExceptionBreakpoints() => _breakpoints.Exceptions;

	public void SetExceptionBreakpoint(string filter, bool enabled, string? condition) =>
		_breakpoints.SetException(filter, enabled, condition);

	public IReadOnlyList<DebugThread> GetThreads() => _session?.Threads ?? [];

	public IReadOnlyList<DebugStackFrame> GetCallStack() {
		lock (_callStack) return [.. _callStack];
	}

	public string? GetStopTiming() => GetFocusedFrame() is { } frame && IsTopFrame(frame) ? _session?.StopTiming : null;

	public DebugStackFrame? GetFocusedFrame() {
		lock (_callStack) {
			foreach (DebugStackFrame frame in _callStack) {
				if (frame.Id == _focusedFrameId) return frame;
			}

			return _callStack.Count > 0 ? _callStack[0] : null;
		}
	}

	public void FocusStackFrame(int frameId) {
		_focusedFrameId = frameId;

		if (GetFocusedFrame() is { SourcePath: { Length: > 0 } path } frame) RevealSource?.Invoke(new DebugReveal(path, frame.Line, frame.Column, IsTopFrame(frame), null));

		_modelChanged?.Invoke();
	}

	public int? GetFocusedThread() => FocusedThreadId;

	public Task<IReadOnlyList<DebugStackFrame>> ThreadStackAsync(int threadId) =>
		_session?.StackTraceAsync(threadId, 0, 200) ?? Task.FromResult<IReadOnlyList<DebugStackFrame>>([]);

	public async Task FocusThreadFrameAsync(int threadId, int frameId) {
		if (_session is not { } session) return;

		if (threadId != FocusedThreadId) {
			IReadOnlyList<DebugStackFrame> frames = await session.StackTraceAsync(threadId, 0, 200).ConfigureAwait(false);
			FocusedThreadId = threadId;

			lock (_callStack) {
				_callStack.Clear();
				_callStack.AddRange(frames);
			}
		}

		FocusStackFrame(frameId);
	}

	public Task<string?> SetVariableAsync(int variablesReference, string name, string value) =>
		_session?.SetVariableAsync(variablesReference, name, value, HexDisplay) ?? Task.FromResult<string?>(null);

	public IReadOnlyList<string> GetWatchExpressions() {
		lock (_watches) return [.. _watches];
	}

	public void RestoreWatchExpressions(IReadOnlyList<string> expressions) {
		lock (_watches) {
			_watches.Clear();
			_watches.AddRange(expressions);
		}

		_modelChanged?.Invoke();
	}

	public void AddWatchExpression(string expression) {
		lock (_watches) _watches.Add(expression);

		_modelChanged?.Invoke();
	}

	public void RenameWatchExpression(int index, string expression) {
		lock (_watches) {
			if (index < 0 || index >= _watches.Count) return;

			_watches[index] = expression;
		}

		_modelChanged?.Invoke();
	}

	public void RemoveWatchExpression(int index) {
		lock (_watches) {
			if (index < 0 || index >= _watches.Count) return;

			_watches.RemoveAt(index);
		}

		_modelChanged?.Invoke();
	}

	public void RemoveAllWatchExpressions() {
		lock (_watches) _watches.Clear();

		_modelChanged?.Invoke();
	}

	public void OnStateChanged(Action handler) {
		_stateChanged -= handler;
		_stateChanged += handler;
	}

	public void OnModelChanged(Action handler) {
		_modelChanged -= handler;
		_modelChanged += handler;
	}

	public void OnOutput(Action<DebugOutput> handler) {
		_output -= handler;
		_output += handler;
	}

	public DebugCapabilities GetCapabilities() => _session?.Capabilities ?? new DebugCapabilities();

	public Task<IReadOnlyList<DebugScope>> ScopesAsync(int frameId) =>
		_session?.ScopesAsync(frameId) ?? Task.FromResult<IReadOnlyList<DebugScope>>([]);

	public bool HexDisplay {
		get;
		set {
			if (field == value) return;

			field = value;
			_modelChanged?.Invoke();
		}
	}

	public Task<IReadOnlyList<DebugVariable>> VariablesAsync(int variablesReference) =>
		_session?.VariablesAsync(variablesReference, HexDisplay) ?? Task.FromResult<IReadOnlyList<DebugVariable>>([]);

	public Task<DebugVariable?> EvaluateAsync(string expression, string context) =>
		_session?.EvaluateAsync(expression, GetFocusedFrame()?.Id, context, HexDisplay)
			?? Task.FromResult<DebugVariable?>(null);

	private void WithThread(Func<DebugSession, int, Task> action) {
		if (_session is not { } session) return;

		int thread = FocusedThreadId ?? session.StoppedThreadId ?? (session.Threads.Count > 0 ? session.Threads[0].Id : 0);

		if (thread == 0) return;

		_ = action(session, thread);
	}

	private async Task RefreshCallStackAsync(DebugSession session, bool reveal = true) {
		if (session.StoppedThreadId is not { } thread) return;

		IReadOnlyList<DebugStackFrame> frames = await session.StackTraceAsync(thread, 0, 200).ConfigureAwait(false);
		DebugStackFrame? top = TopStackFrame(frames, session.StopReason);

		if (top is null) {
			await session.RefreshThreadsAsync().ConfigureAwait(false);

			foreach (DebugThread candidate in session.Threads) {
				if (candidate.Id == thread) continue;

				IReadOnlyList<DebugStackFrame> other = await session.StackTraceAsync(candidate.Id, 0, 200).ConfigureAwait(false);

				if (TopStackFrame(other, session.StopReason) is not { } found) continue;

				thread = candidate.Id;
				frames = other;
				top = found;
				break;
			}
		}

		FocusedThreadId = thread;

		int focusedIndex = -1;

		lock (_callStack) {
			if (!reveal) focusedIndex = _callStack.FindIndex(frame => frame.Id == _focusedFrameId);

			_callStack.Clear();
			_callStack.AddRange(frames);
		}

		if (!reveal && focusedIndex >= 0 && focusedIndex < frames.Count) _focusedFrameId = frames[focusedIndex].Id;
		else if (frames.Count > 0) {
			DebugStackFrame focused = top ?? frames[0];
			_focusedFrameId = focused.Id;

			DebugExceptionInfo? exception = session.StopReason == "exception" ? await session.ExceptionInfoAsync(thread).ConfigureAwait(false) : null;

			if (exception is not null) exception = exception with { StackTrace = StackText(frames) };

			if (reveal && focused.SourcePath is { Length: > 0 } path) RevealSource?.Invoke(new DebugReveal(path, focused.Line, focused.Column, focused == frames[0], exception));
		}

		_modelChanged?.Invoke();
	}

	private static readonly string[] KeepSubtleFrameAtTopReasons = ["breakpoint", "step", "function breakpoint"];

	public static DebugStackFrame? TopStackFrame(IReadOnlyList<DebugStackFrame> frames, string? stopReason) {
		bool keepSubtle = stopReason is not null && Array.IndexOf(KeepSubtleFrameAtTopReasons, stopReason) >= 0;

		foreach (DebugStackFrame frame in frames) {
			if (frame.SourcePath is not { Length: > 0 } path || !File.Exists(path)) continue;

			if (keepSubtle || frame.PresentationHint is not ("deemphasize" or "subtle")) return frame;
		}

		return null;
	}

	public int? FocusedThreadId { get; private set; }

	private void ClearCallStack() {
		lock (_callStack) _callStack.Clear();

		_focusedFrameId = -1;
		FocusedThreadId = null;
		ExceptionCleared?.Invoke();
		_modelChanged?.Invoke();
	}

	private bool IsTopFrame(DebugStackFrame frame) {
		lock (_callStack) return _callStack.Count > 0 && _callStack[0].Id == frame.Id;
	}

	private void OnBreakpointChanged(JsonNode? breakpoint) {
		if (breakpoint?["id"]?.GetValue<int>() is not { } id) return;

		(string Path, int Line) target;

		lock (_adapterBreakpoints) {
			if (!_adapterBreakpoints.TryGetValue(id, out target)) return;
		}

		_ignoreBreakpointChanges = true;

		try {
			_breakpoints.Verify(target.Path, [(target.Line, breakpoint["verified"]?.GetValue<bool>() ?? false, breakpoint["line"]?.GetValue<int>(), breakpoint["message"]?.GetValue<string>())]);
		}
		finally {
			_ignoreBreakpointChanges = false;
		}
	}

	private Task SendBreakpointsAsync() =>
		Task.WhenAll([.. Snapshot().Select(SendBreakpointsAsync)]);

	private async Task SendBreakpointsAsync(DebugSession session) {
		HashSet<string>? sent;

		lock (_sessions) _sentPaths.TryGetValue(session, out sent);

		if (!session.IsRunning || sent is null) return;

		bool activated = _breakpoints.Activated;

		HashSet<string> current = new(_breakpoints.Paths, StringComparer.OrdinalIgnoreCase);

		foreach (string cleared in sent) {
			if (current.Contains(cleared)) continue;

			await session.SetBreakpointsAsync(cleared, []).ConfigureAwait(false);
		}

		sent.Clear();

		foreach (string path in current) {
			sent.Add(path);
			JsonArray payload = [];
			List<int> lines = [];
			List<ProfilePoint> profiles = [];

			foreach (SourceBreakpoint breakpoint in _breakpoints.For(path)) {
				if (!activated || !breakpoint.Enabled) continue;

				JsonObject entry = new() { ["line"] = breakpoint.Line };

				if (breakpoint.Condition is { Length: > 0 } condition &&
					session.Capabilities.ConditionalBreakpoints) entry["condition"] = condition;

				if (breakpoint.HitCondition is { Length: > 0 } hit &&
					session.Capabilities.HitConditionalBreakpoints) entry["hitCondition"] = hit;

				if (breakpoint.Profile == ProfilePoint.None && breakpoint.LogMessage is { Length: > 0 } log &&
					session.Capabilities.LogPoints) entry["logMessage"] = log;

				payload.Push(entry);
				lines.Add(breakpoint.Line);
				profiles.Add(breakpoint.Profile);
			}

			JsonNode? response = await session.SetBreakpointsAsync(path, payload).ConfigureAwait(false);

			if (response?["breakpoints"] is not JsonArray verified) continue;

			List<(int, bool, int?, string?)> results = [];

			lock (_adapterBreakpoints) {
				for (int i = 0; i < verified.Count && i < lines.Count; i++) {
					if (verified[i]?["id"]?.GetValue<int>() is not { } id) continue;

					_adapterBreakpoints[id] = (path, lines[i]);

					if (profiles[i] == ProfilePoint.None) _profilePoints.Remove(id);
					else _profilePoints[id] = profiles[i];
				}
			}

			for (int i = 0; i < verified.Count && i < lines.Count; i++) {
				results.Add((lines[i],
					verified[i]?["verified"]?.GetValue<bool>() ?? false,
					verified[i]?["line"]?.GetValue<int>(),
					verified[i]?["message"]?.GetValue<string>()));
			}

			_ignoreBreakpointChanges = true;

			try {
				_breakpoints.Verify(path, results);
			}
			finally {
				_ignoreBreakpointChanges = false;
			}
		}

		JsonArray functions = [];

		foreach (FunctionBreakpoint breakpoint in _breakpoints.Functions) {
			if (!activated || !breakpoint.Enabled) continue;

			functions.Push(new JsonObject { ["name"] = breakpoint.Name });
		}

		await session.SetFunctionBreakpointsAsync(functions).ConfigureAwait(false);

		JsonArray filters = [];

		foreach (ExceptionBreakpoint breakpoint in _breakpoints.Exceptions) {
			if (breakpoint.Enabled) filters.Push(breakpoint.Filter);
		}

		await session.SetExceptionBreakpointsAsync(filters).ConfigureAwait(false);
	}

	public void Dispose() {
		if (_disposed) return;

		_disposed = true;
		_breakpoints.Save();
		foreach (DebugSession session in Snapshot()) session.Dispose();

		lock (_sessions) _sessions.Clear();
		_session = null;
	}
}
