using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

using Microsoft.Win32.SafeHandles;

namespace Forge.Extensions.Cpp;

internal sealed class CppIndex : IDisposable
{
	private const int MaximumFileBytes = 8 * 1024 * 1024;
	private const int WatchDelayMilliseconds = 200;

	private static readonly string[] Extensions = [".h", ".hpp", ".hh", ".hxx", ".h++", ".inl", ".inc", ".ipp", ".tpp", ".cpp", ".cc", ".cxx", ".c++", ".c", ".ixx", ".cppm"];

	private readonly record struct Reference(int File, int Symbol, int Next);

	private readonly Lock _sync = new();
	private readonly Dictionary<string, int> _paths = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<CppFile?> _files = [];
	private readonly List<Reference> _references = [];
	private readonly Dictionary<string, int> _heads = new(StringComparer.Ordinal);
	private readonly List<CppNode> _nodes = [];
	private readonly Dictionary<string, CppNode> _nodeByPath = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, List<CppNode>> _byFileName = new(StringComparer.OrdinalIgnoreCase);
	private ConcurrentDictionary<CppNode, CppClosure> _closures = [];
	private int _generation;
	private readonly Dictionary<string, (string Text, CppFile File)> _open = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
	private volatile CppNames _names = new();
	private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private int _stale;
	private string[] _systemDirectories = [];
	private FileSystemWatcher? _watcher;
	private Timer? _watchTimer;
	private volatile bool _disposed;

	public Task Ready => _ready.Task;

	public int Count {
		get {
			lock (_sync) return _paths.Count;
		}
	}

	public static bool Handles(ReadOnlySpan<char> path) {
		ReadOnlySpan<char> extension = Path.GetExtension(path);

		foreach (string candidate in Extensions)
			if (extension.Equals(candidate, StringComparison.OrdinalIgnoreCase)) return true;

		return false;
	}

	public static string Normalize(string path) => path.Contains('/') ? path.Replace('/', '\\') : path;

	public void Start(string? workspace, string? opened) {
		workspace = workspace is null ? null : Normalize(workspace);
		opened = opened is null ? null : Normalize(opened);

		try {
			if (workspace is not null && Directory.Exists(workspace)) {
				AddAll(Enumerate(workspace, recurse: true), system: false);
				Watch(workspace);
			}

			if (opened is not null && (workspace is null || !opened.StartsWith(workspace, StringComparison.OrdinalIgnoreCase)) && Path.GetDirectoryName(opened) is { } directory) AddAll(Enumerate(directory, recurse: false), system: false);

			AddSystemHeaders();
			Trim();
		}
		finally {
			_ready.TrySetResult();
		}
	}

	private void Trim() {
		CppParser.ReleaseBuffers();
		ReadPool.Clear();
		_names = new CppNames();

		lock (_sync) {
			_references.TrimExcess();
			_heads.TrimExcess();
			_nodes.TrimExcess();
			_files.TrimExcess();
		}
	}

	private static IEnumerable<string> Enumerate(string root, bool recurse) {
		Stack<string> pending = new([root]);

		while (pending.TryPop(out string? directory)) {
			string[] files;
			string[] directories;

			try {
				files = Directory.GetFiles(directory);
				directories = recurse ? Directory.GetDirectories(directory) : [];
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				continue;
			}

			foreach (string file in files)
				if (Handles(file)) yield return file;

			foreach (string child in directories) {
				if (Path.GetFileName(child.AsSpan()) is ['.', ..] or "node_modules" or "__pycache__") continue;

				if ((System.IO.File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
			}
		}
	}

	private void AddAll(IEnumerable<string> paths, bool system) {
		ParallelOptions options = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

		Parallel.ForEach(Unbuffered(paths), options, (path, state) => {
			if (_disposed) {
				state.Stop();
				return;
			}

			if (ParseDisk(path, system) is { } file) Add(file);
		});
	}

	private static Partitioner<string> Unbuffered(IEnumerable<string> paths) => Partitioner.Create(paths, EnumerablePartitionerOptions.NoBuffering);

	private CppFile? ParseDisk(string path, bool system) => WithText(path, text => CppParser.Parse(path, text, _names, system));

	private delegate T Reader<T>(ReadOnlySpan<char> text);

	private static readonly ConcurrentBag<ReadBuffers> ReadPool = [];

	private sealed class ReadBuffers
	{
		public byte[] Bytes = [];
		public char[] Characters = [];
	}

	private static T? WithText<T>(string path, Reader<T> read) where T : class {
		if (!ReadPool.TryTake(out ReadBuffers? buffers)) buffers = new ReadBuffers();

		try {
			if (!ReadBytes(path, buffers, out ReadOnlySpan<byte> content)) return null;

			Encoding encoding = content is [0xFF, 0xFE, ..] ? Encoding.Unicode : content is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : Encoding.UTF8;

			if (content.StartsWith(encoding.Preamble)) content = content[encoding.Preamble.Length..];

			if (buffers.Characters.Length < content.Length + 1) buffers.Characters = new char[Math.Max(64 * 1024, content.Length + 1)];

			return read(buffers.Characters.AsSpan(0, encoding.GetChars(content, buffers.Characters)));
		}
		finally {
			ReadPool.Add(buffers);
		}
	}

	private static bool ReadBytes(string path, ReadBuffers buffers, out ReadOnlySpan<byte> content) {
		content = default;

		try {
			using SafeFileHandle handle = System.IO.File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			long length = RandomAccess.GetLength(handle);

			if (length > MaximumFileBytes) return false;

			if (buffers.Bytes.Length < length + 1) buffers.Bytes = new byte[Math.Max(64 * 1024, length + 1)];

			int read = 0;

			while (read < length && RandomAccess.Read(handle, buffers.Bytes.AsSpan(read, (int)length - read), read) is > 0 and int added) read += added;

			content = buffers.Bytes.AsSpan(0, read);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return false;
		}
	}

	private void Add(CppFile file) {
		lock (_sync) {
			CppFile? replaced = null;

			if (_paths.TryGetValue(file.Path, out int previous)) {
				replaced = _files[previous];
				Unlink(previous);
			}

			int id = _files.Count;
			_files.Add(file);
			_paths[file.Path] = id;

			if (!_nodeByPath.TryGetValue(file.Path, out CppNode? node)) {
				node = new CppNode(_nodes.Count, file.Path);
				_nodes.Add(node);
				_nodeByPath[file.Path] = node;
				ref List<CppNode>? named = ref CollectionsMarshal.GetValueRefOrAddDefault(_byFileName, Path.GetFileName(file.Path), out _);
				(named ??= []).Add(node);
			}

			file.Node = node;
			node.File = file;

			if (replaced is null) _generation++;

			if (replaced is null || !replaced.Includes.AsSpan().SequenceEqual(file.Includes)) _closures = [];

			Link(id, file);

			if (_stale > 50_000 && _stale > _references.Count / 3) Compact();
		}
	}

	private void Link(int id, CppFile file) {
		for (int i = 0; i < file.Symbols.Length; i++) {
			ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(_heads, file.Symbols[i].Name, out bool exists);
			_references.Add(new Reference(id, i, exists ? head : -1));
			head = _references.Count - 1;
		}
	}

	private void Unlink(int id) {
		if (_files[id] is not { } file) return;

		_files[id] = null;
		_paths.Remove(file.Path);
		_stale += file.Symbols.Length;
	}

	private void Remove(int id) {
		if (_files[id] is not { } file) return;

		Unlink(id);
		file.Node.File = null;
		_generation++;
		_closures = [];
	}

	private void Compact() {
		_references.Clear();
		_heads.Clear();
		_stale = 0;

		for (int id = 0; id < _files.Count; id++)
			if (_files[id] is { } file) Link(id, file);
	}

	public void DocumentChanged(string path, string text) {
		path = Normalize(path);

		lock (_sync) {
			_open[path] = _open.TryGetValue(path, out (string Text, CppFile File) known) ? (text, known.File) : (text, null!);
		}
	}

	public void DocumentClosed(string path) {
		path = Normalize(path);

		lock (_sync) {
			if (!_open.Remove(path)) return;
		}

		if (ParseDisk(path, IsSystem(path)) is { } file) Add(file);
	}

	public CppFile Current(string path, string text) {
		lock (_sync) {
			if (_open.TryGetValue(path, out (string Text, CppFile File) known) && known.File is not null && ReferenceEquals(known.Text, text) && _paths.TryGetValue(path, out int id) && ReferenceEquals(_files[id], known.File)) return known.File;
		}

		CppFile file = CppParser.Parse(path, text, _names, IsSystem(path));
		Add(file);

		lock (_sync) _open[path] = (text, file);

		return file;
	}

	public string? OpenText(string path) {
		lock (_sync) return _open.TryGetValue(path, out (string Text, CppFile File) known) ? known.Text : null;
	}

	public bool Mentions(string path, string name) {
		if (OpenText(path) is { } open) return open.Contains(name, StringComparison.Ordinal);

		if (!ReadPool.TryTake(out ReadBuffers? buffers)) buffers = new ReadBuffers();

		try {
			if (!ReadBytes(path, buffers, out ReadOnlySpan<byte> content)) return false;

			Span<byte> wanted = stackalloc byte[Math.Min(name.Length * 3, 768)];
			return !Encoding.UTF8.TryGetBytes(name, wanted, out int written) || content.IndexOf(wanted[..written]) >= 0 || content is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];
		}
		finally {
			ReadPool.Add(buffers);
		}
	}

	public string Read(string path) {
		lock (_sync) {
			if (_open.TryGetValue(path, out (string Text, CppFile File) known)) return known.Text;
		}

		return WithText(path, static text => text.ToString()) ?? string.Empty;
	}

	private bool IsSystem(string path) {
		foreach (string directory in _systemDirectories)
			if (path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)) return true;

		return false;
	}

	public CppFile? File(string path) {
		lock (_sync) return _paths.TryGetValue(path, out int id) ? _files[id] : null;
	}

	public CppFile[] Files() {
		lock (_sync) return [.. _files.OfType<CppFile>()];
	}

	public List<CppHit> Lookup(ReadOnlySpan<char> name) {
		List<CppHit> found = [];

		lock (_sync) {
			if (!_heads.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out int at)) return found;

			for (; at >= 0; at = _references[at].Next)
				if (_files[_references[at].File] is { } file) found.Add(new CppHit(file, _references[at].Symbol));
		}

		return found;
	}

	public static int Proximity(ReadOnlySpan<char> left, ReadOnlySpan<char> right) {
		int length = Math.Min(left.Length, right.Length);
		int shared = 0;

		for (int i = 0; i < length; i++) {
			char a = left[i];

			if (a != right[i] && char.ToLowerInvariant(a) != char.ToLowerInvariant(right[i])) break;

			if (a is '\\' or '/') shared++;
		}

		return shared;
	}

	public CppFile? Include(CppFile from, string include) {
		lock (_sync) return Nearest(Candidates(from, include), from)?.File;
	}

	private static CppNode? Nearest(CppNode[] candidates, CppFile root) {
		if (candidates.Length < 2) return candidates.Length == 0 ? null : candidates[0];

		CppNode best = candidates[0];
		int bestScore = -1;

		foreach (CppNode candidate in candidates) {
			int score = Proximity(candidate.Path, root.Path);

			if (score <= bestScore) continue;

			best = candidate;
			bestScore = score;
		}

		return best;
	}

	private CppNode[] Candidates(CppFile from, ReadOnlySpan<char> include) {
		ReadOnlySpan<char> name = Path.GetFileName(include);

		if (!_byFileName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out List<CppNode>? nodes)) return [];

		if (nodes.Count == 1) return nodes[0].File is null ? [] : [nodes[0]];

		List<CppNode> best = [];
		int bestScore = int.MinValue;
		ReadOnlySpan<char> directory = Path.GetDirectoryName(from.Path.AsSpan());

		foreach (CppNode node in nodes) {
			if (node.File is null) continue;

			int score = EndsWith(node.Path, include) ? 1 : 0;

			if (name.Length == include.Length && Path.GetDirectoryName(node.Path.AsSpan()).Equals(directory, StringComparison.OrdinalIgnoreCase)) score += 2;

			if (score < bestScore) continue;

			if (score > bestScore) best.Clear();

			best.Add(node);
			bestScore = score;
		}

		return [.. best];
	}

	private static bool EndsWith(ReadOnlySpan<char> path, ReadOnlySpan<char> include) {
		while (include.StartsWith("../") || include.StartsWith("..\\") || include.StartsWith("./") || include.StartsWith(".\\")) include = include[(include.IndexOfAny('/', '\\') + 1)..];

		if (path.Length <= include.Length || path[^(include.Length + 1)] is not ('\\' or '/')) return false;

		path = path[^include.Length..];

		for (int i = 0; i < include.Length; i++) {
			char a = include[i] == '/' ? '\\' : char.ToLowerInvariant(include[i]);
			char b = path[i] == '/' ? '\\' : char.ToLowerInvariant(path[i]);

			if (a != b) return false;
		}

		return true;
	}

	private CppNode[][] Targets(CppFile file) {
		int generation = Volatile.Read(ref _generation);

		if (file.Targets is { } known && known.Generation == generation) return known.Nodes;

		CppNode[][] nodes = new CppNode[file.Includes.Length][];

		lock (_sync) {
			for (int i = 0; i < nodes.Length; i++) nodes[i] = Candidates(file, file.Includes[i]);
		}

		file.Targets = (generation, nodes);
		return nodes;
	}

	public CppClosure Closure(CppFile root) {
		ConcurrentDictionary<CppNode, CppClosure> closures = _closures;

		if (closures.TryGetValue(root.Node, out CppClosure? known)) return known;

		int count;

		lock (_sync) count = _nodes.Count;

		ulong[] reached = new ulong[(count + 63) >> 6];
		Stack<CppFile> pending = new([root]);
		reached[root.Node.Id >> 6] |= 1ul << (root.Node.Id & 63);

		while (pending.TryPop(out CppFile? file)) {
			foreach (CppNode[] candidates in Targets(file)) {
				if (Nearest(candidates, root) is not { File: { } next } node || node.Id >= count) continue;

				ref ulong word = ref reached[node.Id >> 6];
				ulong bit = 1ul << (node.Id & 63);

				if ((word & bit) != 0) continue;

				word |= bit;
				pending.Push(next);
			}
		}

		return closures.GetOrAdd(root.Node, new CppClosure(reached));
	}

	private void AddSystemHeaders() {
		_systemDirectories = SystemDirectories();

		if (_systemDirectories.Length == 0) return;

		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		CppFile[] pending = Files();

		while (pending.Length > 0 && !_disposed) {
			List<string> missing = [];

			lock (_sync) {
				foreach (CppFile file in pending) {
					foreach (string include in file.Includes) {
						if (!seen.Add(include) || _byFileName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Path.GetFileName(include.AsSpan()), out _)) continue;

						missing.Add(include);
					}
				}
			}

			List<string> found = [];

			foreach (string include in missing) {
				foreach (string directory in _systemDirectories) {
					string path = Path.GetFullPath(Path.Combine(directory, include));

					if (!System.IO.File.Exists(path)) continue;

					found.Add(path);
					break;
				}
			}

			AddAll(found, system: true);

			List<CppFile> added = [];

			foreach (string path in found)
				if (File(path) is { } file) added.Add(file);

			pending = [.. added];
		}
	}

	private static string[] SystemDirectories() {
		List<string> found = [];

		try {
			foreach (Environment.SpecialFolder folder in (Environment.SpecialFolder[])[Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86]) {
				string root = Path.Combine(Environment.GetFolderPath(folder), "Microsoft Visual Studio");

				if (!Directory.Exists(root)) continue;

				foreach (string year in Directory.GetDirectories(root)) {
					foreach (string edition in Directory.GetDirectories(year)) {
						if (Newest(Path.Combine(edition, "VC", "Tools", "MSVC")) is { } tools && Directory.Exists(Path.Combine(tools, "include"))) found.Add(Path.Combine(tools, "include"));
					}
				}
			}

			if (found.Count > 1) found = [found.MaxBy(static path => path, StringComparer.OrdinalIgnoreCase)!];

			if (Newest(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "Include")) is { } kit) {
				foreach (string part in (string[])["ucrt", "um", "shared", "winrt"]) found.Add(Path.Combine(kit, part));
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
		}

		return [.. found];
	}

	private static string? Newest(string directory) {
		if (!Directory.Exists(directory)) return null;

		return Directory.GetDirectories(directory).MaxBy(static path => Version.TryParse(Path.GetFileName(path), out Version? version) ? version : new Version());
	}

	private void Watch(string root) {
		if (_disposed) return;

		_watchTimer = new Timer(_ => Drain());
		_watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, InternalBufferSize = 64 * 1024 };
		_watcher.Created += (_, change) => Changed(change.FullPath);
		_watcher.Changed += (_, change) => Changed(change.FullPath);
		_watcher.Deleted += (_, change) => Changed(change.FullPath);
		_watcher.Renamed += (_, change) => {
			Changed(change.OldFullPath);
			Changed(change.FullPath);
		};
		_watcher.EnableRaisingEvents = true;
	}

	private void Changed(string path) {
		if (!Handles(path)) return;

		lock (_changed) _changed.Add(path);

		_watchTimer?.Change(WatchDelayMilliseconds, Timeout.Infinite);
	}

	private void Drain() {
		string[] paths;

		lock (_changed) {
			paths = [.. _changed];
			_changed.Clear();
		}

		foreach (string path in paths) {
			if (_disposed) return;

			lock (_sync)
				if (_open.ContainsKey(path)) continue;

			if (System.IO.File.Exists(path)) {
				if (ParseDisk(path, system: false) is { } file) Add(file);
			}
			else {
				lock (_sync)
					if (_paths.TryGetValue(path, out int id)) Remove(id);
			}
		}
	}

	public void Dispose() {
		_disposed = true;
		_watcher?.Dispose();
		_watchTimer?.Dispose();
	}
}
