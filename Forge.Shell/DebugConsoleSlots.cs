using Forge.Common.Debug;
using Forge.Workbench;

namespace Forge.Shell;

public sealed class DebugConsoleSlots
{
	private readonly PanelPart _panel;
	private readonly IDebug _debugger;
	private readonly Action<Action> _post;
	private readonly Lock _sync = new();
	private readonly Dictionary<string, int> _slots = [];
	private readonly List<string?> _owners = [];

	public DebugConsoleSlots(PanelPart panel, IDebug debugger, Action<Action> post) {
		_panel = panel;
		_debugger = debugger;
		_post = post;

		panel.DebugConsoleAdded += Wire;

		foreach (DebugConsoleView console in panel.DebugConsoles) Wire(console);

		debugger.SessionStarted += Started;
		debugger.SessionEnded += Ended;
		debugger.OnOutput(Output);
	}

	public int Count => _panel.DebugConsoles.Count;

	private void Wire(DebugConsoleView console) {
		console.Post = action => _post(action);
		console.Evaluate = expression => Owner(console) is { } id ? _debugger.EvaluateAsync(id, expression, "repl") : _debugger.EvaluateAsync(expression, "repl");
		console.LoadChildren = reference => Owner(console) is { } id ? _debugger.VariablesAsync(id, reference) : _debugger.VariablesAsync(reference);
	}

	private string? Owner(DebugConsoleView console) {
		int index = IndexOf(console);

		lock (_sync) return index >= 0 && index < _owners.Count ? _owners[index] : null;
	}

	private int IndexOf(DebugConsoleView console) {
		IReadOnlyList<DebugConsoleView> consoles = _panel.DebugConsoles;

		for (int i = 0; i < consoles.Count; i++) {
			if (ReferenceEquals(consoles[i], console)) return i;
		}

		return -1;
	}

	private void Started(string id) {
		int slot;

		lock (_sync) {
			slot = _owners.IndexOf(null);

			if (slot < 0) {
				slot = _owners.Count;
				_owners.Add(null);
			}

			_owners[slot] = id;
			_slots[id] = slot;
		}

		_post(() => {
			_panel.EnsureDebugConsoles(slot + 1);
			_panel.DebugConsoles[slot].Clear();
		});
	}

	private void Ended(string id) {
		lock (_sync) {
			if (!_slots.Remove(id, out int slot)) return;

			_owners[slot] = null;
		}
	}

	private void Output(DebugOutput output) {
		int slot = 0;

		if (output.SessionId is { } id) {
			lock (_sync) slot = _slots.GetValueOrDefault(id);
		}

		_post(() => {
			IReadOnlyList<DebugConsoleView> consoles = _panel.DebugConsoles;

			consoles[Math.Min(slot, consoles.Count - 1)].Append(output.Category, output.Text);
		});
	}
}
