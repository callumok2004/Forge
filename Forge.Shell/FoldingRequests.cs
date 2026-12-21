using Forge.Common.Commands;
using Forge.Core;
using Forge.Editor;
using Forge.Text;

namespace Forge.Shell;

internal static class FoldingRequests
{
	private const int DelayMilliseconds = 200;

	public static void Tick(TextView view, string? path, ILanguageFeatures? features, Action refresh) {
		if (!Settings.Current.Folding) {
			if (view.Folding is null) return;

			view.Folding.SetAll(false);
			view.ApplyFolds();
			view.Folding = null;
			return;
		}

		FoldingModel folding = view.Folding ??= new FoldingModel();

		view.TakeFoldRanges();

		ILanguageFeatures? provider = !Settings.Current.FoldingByIndentation && path is not null && features?.Handles(path) == true ? features : null;
		object source = provider is null ? Settings.Current.FoldingByIndentation : provider;
		TextSnapshot snapshot = view.Snapshot;

		if (folding.RequestedVersion == snapshot.Version && Equals(folding.RequestedFrom, source)) return;

		bool first = folding.RequestedVersion < 0;
		folding.RequestedVersion = snapshot.Version;
		folding.RequestedFrom = source;
		bool offSide = FoldRanges.IsOffSide(view.Path);
		int tabWidth = view.GetTabWidth();

		_ = Task.Run(async () => {
			if (!first) await Task.Delay(DelayMilliseconds).ConfigureAwait(false);
			if (folding.RequestedVersion != snapshot.Version) return;

			if (first || provider is null) Offer(FoldRanges.FromIndentation(snapshot, tabWidth, offSide), provider is null);
			if (provider is null) return;

			IReadOnlyList<(int Start, int End, string? Kind)> found = await provider.FoldingRangesAsync(path!).ConfigureAwait(false);

			if (folding.RequestedVersion != snapshot.Version) return;

			if (found.Count > 0) Offer(FoldRanges.Sanitize([.. found.Select(static range => new FoldRange(range.Start, range.End, KindOf(range.Kind)))]), true);
			else Offer(FoldRanges.FromIndentation(snapshot, tabWidth, offSide), false);
		});

		void Offer(List<FoldRange> ranges, bool final) {
			folding.Offer(new FoldingModel.Result(snapshot.Version, ranges, final));
			refresh();
		}
	}

	private static FoldKind KindOf(string? kind) => kind switch {
		"comment" => FoldKind.Comment,
		"imports" => FoldKind.Imports,
		"region" => FoldKind.Region,
		_ => FoldKind.None,
	};
}
