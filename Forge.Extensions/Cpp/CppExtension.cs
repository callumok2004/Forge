using Forge.Common.Commands;
using Forge.Common.Extensions;
using Forge.Extensions.Host;

namespace Forge.Extensions.Cpp;

public sealed class CppExtension : ForgeExtension
{
	private const string StatusId = "cpp.index";

	private CppIndex? _index;
	private ICommandHost? _host;

	public override string Identifier => "forge.cpp";

	public override string DisplayName => "C/C++";

	public override string Description => "C and C++ navigation: definitions, declarations, references, hovers and outline without any build setup";

	public override ActivationEvent Activation => ActivationEvent.FileOpened;

	public override bool ActivatesIn(string? workspacePath) => false;

	public override bool ActivatesFor(string filePath) => CppIndex.Handles(filePath);

	protected override void OnActivate(IExtensionContext context) {
		ICommandHost host = context.GetHost();
		CppIndex index = new();
		_host = host;
		_index = index;

		host.ObserveDocuments((kind, path, text) => {
			if (!CppIndex.Handles(path)) return;

			if (kind is DocumentEvent.Opened or DocumentEvent.Changed && text is not null) index.DocumentChanged(path, text);
			else if (kind == DocumentEvent.Closed) ThreadPool.QueueUserWorkItem(_ => index.DocumentClosed(path));
		});

		host.ProvideLanguageFeatures(new CppFeatures(index, index.OpenText));
		host.SetStatusItem(StatusId, "sync~spin", "Indexing C++", null);

		string? workspace = host.GetWorkspacePath();
		string? active = host.GetActiveFilePath();

		if (active is not null && ActivatesFor(active) && host.GetDocumentText(active) is { } opened) index.DocumentChanged(active, opened);

		Thread worker = new(() => {
			index.Start(workspace, active);
			GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
			host.RemoveStatusItem(StatusId);
			host.Refresh();
		}) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "C++ index" };

		worker.Start();
	}

	public override void Deactivate() {
		_index?.Dispose();
		_index = null;
		_host?.RemoveStatusItem(StatusId);
	}
}
