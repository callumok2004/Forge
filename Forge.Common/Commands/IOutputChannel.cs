namespace Forge.Common.Commands;

public enum OutputLevel
{
	Trace,
	Debug,
	Info,
	Warning,
	Error,
}

public interface IOutputChannel
{
	string GetName();
	int GetCount();

	void OnAppended(Action<IOutputChannel> handler);

	void Append(string line);
	void Append(string line, OutputLevel level);
	void AppendRaw(string line);
	void Clear();

	long GetStart();
	long Read(long from, List<string> into);
	string ReadAll();
}

public interface IOutputChannels
{
	IReadOnlyList<IOutputChannel> All();

	void OnAdded(Action handler);

	IOutputChannel Get(string name);
}
