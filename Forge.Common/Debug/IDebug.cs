namespace Forge.Common.Debug;

public interface IDebug
{
	event Action<string, string, int>? ProcessStarted;

	event Action<string>? SessionStarted;

	event Action<string>? SessionEnded;

	Func<string, ProfilePoint, Task>? ProfilePointHit { get; set; }

	DebugState GetState();

	bool IsActive();

	IReadOnlyList<DebugConfiguration> GetConfigurations();

	string? GetSelectedConfiguration();

	void SelectConfiguration(string name);

	void SetLaunchOption(string configuration, int index, bool enabled, string? value);

	void AddLaunchOption(string configuration, string arguments);

	void RemoveLaunchOption(string configuration, int index);

	void SetLaunchSetting(string configuration, string key, System.Text.Json.Nodes.JsonNode? value);

	void ReloadConfigurations();

	bool StartDebugging(string? configurationName, bool noDebug);

	void RestartSession();

	void StopSession(bool disconnect, bool suspend);

	void Continue();

	void Pause();

	void StepOver();

	void StepInto();

	void StepOut();

	void StepBack();

	void ReverseContinue();

	IReadOnlyList<SourceBreakpoint> GetBreakpoints();

	IReadOnlyList<SourceBreakpoint> GetBreakpointsFor(string path);

	bool ToggleBreakpoint(string path, int line);

	SourceBreakpoint? FindBreakpoint(string path, int line);

	void AddBreakpoint(SourceBreakpoint breakpoint);

	void UpdateBreakpoint(string path, int line, string? condition, string? hitCondition, string? logMessage);

	void RemoveBreakpoint(string path, int line);

	void RemoveAllBreakpoints();

	void EnableOrDisableBreakpoints(bool enable, string? path, int line);

	void SetBreakpointsActivated(bool activated);

	bool AreBreakpointsActivated();

	IReadOnlyList<FunctionBreakpoint> GetFunctionBreakpoints();

	void AddFunctionBreakpoint(string name);

	void RemoveFunctionBreakpoint(string name);

	IReadOnlyList<ExceptionBreakpoint> GetExceptionBreakpoints();

	void SetExceptionBreakpoint(string filter, bool enabled, string? condition);

	IReadOnlyList<DebugThread> GetThreads();

	IReadOnlyList<DebugStackFrame> GetCallStack();

	DebugStackFrame? GetFocusedFrame();

	void FocusStackFrame(int frameId);

	int? GetFocusedThread();

	Task<IReadOnlyList<DebugStackFrame>> ThreadStackAsync(int threadId);

	Task FocusThreadFrameAsync(int threadId, int frameId);

	Task<string?> SetVariableAsync(int variablesReference, string name, string value);

	DebugCapabilities GetCapabilities();

	Task<IReadOnlyList<DebugScope>> ScopesAsync(int frameId);

	Task<IReadOnlyList<DebugVariable>> VariablesAsync(int variablesReference);

	Task<DebugVariable?> EvaluateAsync(string expression, string context);

	bool HexDisplay { get; set; }

	IReadOnlyList<string> GetWatchExpressions();

	void AddWatchExpression(string expression);

	void RenameWatchExpression(int index, string expression);

	void RemoveWatchExpression(int index);

	void RemoveAllWatchExpressions();

	void OnStateChanged(Action handler);

	void OnModelChanged(Action handler);

	void OnOutput(Action<DebugOutput> handler);

	IReadOnlyList<DebugSessionInfo> GetSessions();

	string? GetFocusedSession();

	void FocusSession(string id);

	Task<DebugVariable?> EvaluateAsync(string sessionId, string expression, string context);

	Task<IReadOnlyList<DebugVariable>> VariablesAsync(string sessionId, int variablesReference);

	DebugConfiguration? GetSessionConfiguration(string sessionId);

	Task<string?> ApplyUpdatesAsync(string sessionId, System.Text.Json.Nodes.JsonArray updates);
}
