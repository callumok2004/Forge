namespace Forge.Common.Workspace;

public interface IFileTree
{
	string GetRootPath();
	FileNode GetRoot();

	void EnsureLoaded(FileNode node);
	void Toggle(FileNode node);
	void Flatten(List<FileNode> destination);

	bool Refresh(string directoryPath);

	void CaptureExpanded(List<string> destination);
	void RestoreExpanded(IReadOnlyList<string> paths);
	void CollapseAll();
	FileNode? Reveal(string path);
	void SetGroups(IReadOnlyList<ExplorerGroup>? groups);
}
