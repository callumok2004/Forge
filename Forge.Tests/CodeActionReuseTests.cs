using System.Reflection;

using Forge.Common.Commands;
using Forge.Common.Editor;
using Forge.Editor;
using Forge.Language;
using Forge.Text;

namespace Forge.Tests;

public class CodeActionReuseTests
{
	public class Host : DispatchProxy
	{
		public Dictionary<string, Func<object?>> Answers { get; } = [];

		protected override object? Invoke(MethodInfo? method, object?[]? arguments) {
			if (Answers.TryGetValue(method!.Name, out Func<object?>? answer)) return answer();

			return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
		}
	}

	private static T Fake<T>(Dictionary<string, Func<object?>> answers) where T : class {
		T proxy = DispatchProxy.Create<T, Host>();

		foreach ((string name, Func<object?> answer) in answers) ((Host)(object)proxy).Answers[name] = answer;

		return proxy;
	}

	private static (CodeActionController Controller, ILanguageFeatures Features, UiQueue Queue, TextView View, Func<int> Requests) Create(params CodeActionEntry[] found) {
		int requests = 0;
		TextView view = new(new TextBuffer("class C { }\n"), "a.cs");
		IDocument document = Fake<IDocument>(new() { ["GetBuffer"] = () => view.Buffer });
		IEditorHost host = Fake<IEditorHost>(new() { ["GetActiveFilePath"] = static () => "a.cs", ["GetActiveView"] = () => view, ["GetActiveDocument"] = () => document });
		ILanguageFeatures features = Fake<ILanguageFeatures>(new() { ["Handles"] = static () => true, ["CodeActionsAsync"] = () => { requests++; return Task.FromResult<IReadOnlyList<CodeActionEntry>>(found); } });
		UiQueue queue = new(static () => { });

		return (new CodeActionController(host, queue, new EditorMessageWidget()), features, queue, view, () => requests);
	}

	private static void Settle(UiQueue queue) {
		for (int i = 0; i < 20; i++) {
			Thread.Sleep(5);
			queue.Drain();
		}
	}

	[Fact]
	public void ShortcutReusesTheLightbulbsAnswer() {
		(CodeActionController controller, ILanguageFeatures features, UiQueue queue, TextView view, Func<int> requests) = Create(new CodeActionEntry(0, "Fix", "quickfix", false, null));

		controller.Invoke(features);
		Settle(queue);
		controller.Invoke(features);
		Settle(queue);
		Assert.Equal(1, requests());

		view.Type('x');
		controller.Invoke(features);
		Settle(queue);
		Assert.Equal(2, requests());
	}

	[Fact]
	public void NothingFoundIsAskedAgain() {
		(CodeActionController controller, ILanguageFeatures features, UiQueue queue, _, Func<int> requests) = Create();

		controller.Invoke(features);
		Settle(queue);
		controller.Invoke(features);
		Settle(queue);
		Assert.Equal(2, requests());
	}
}
