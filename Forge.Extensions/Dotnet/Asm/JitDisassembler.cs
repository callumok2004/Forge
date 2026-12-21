using System.Diagnostics;
using System.Text.Json;

using Forge.Common.Commands;
using Forge.Core.Native;
using Forge.Extensions.Dotnet.Server;

using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace Forge.Extensions.Dotnet.Asm;

public sealed record AsmResult(IReadOnlyList<AsmMethod> Methods, string? Error)
{
	public string[]? Lowered { get; init; }
}

public sealed class JitDisassembler(DotnetSettings settings)
{
	private const string Properties = "-getProperty:TargetPath,TargetFrameworks,TargetFrameworkIdentifier";

	private static string HelperPath => Path.Combine(AppContext.BaseDirectory, "JitDump", "Forge.JitDump.dll");

	private readonly record struct Target(string Path, string Framework, string Deps, string[] Frameworks);

	public async Task<AsmResult> RunAsync(string project, string document, int line, bool lower, CancellationToken cancellation) {
		string folder = Path.Combine(Path.GetTempPath(), "forge-jit-" + Guid.NewGuid().ToString("N"));

		try {
			Directory.CreateDirectory(folder);
			(Target? target, string? error) = await BuildAsync(project, null, cancellation).ConfigureAwait(false);

			if (target is not { } built) return new AsmResult([], error);
			if (built.Framework == ".NETFramework") return new AsmResult([], "Only .NET projects are supported, not .NET Framework.");

			return await DumpAsync(built, document, line, lower, folder, cancellation).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) {
			return new AsmResult([], exception.Message);
		}
		finally {
			try {
				Directory.Delete(folder, recursive: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			}
		}
	}

	private async Task<(Target? Target, string? Error)> BuildAsync(string project, string? framework, CancellationToken cancellation) {
		List<string> arguments = ["build", project, "-c", "Release", "-nologo", "-v:q", "-t:Build", Properties, "-getItem:FrameworkReference"];

		if (framework is not null) arguments.Add("-p:TargetFramework=" + framework);

		(int exit, string output, string errors) = await StartAsync(arguments, Path.GetDirectoryName(project)!, null, cancellation).ConfigureAwait(false);

		if (exit != 0) return (null, FirstError(output + "\n" + errors) ?? "The Release build failed.");

		int start = output.IndexOf('{');

		if (start < 0) return (null, "The project could not be evaluated.");

		using JsonDocument json = JsonDocument.Parse(output[start..(output.LastIndexOf('}') + 1)]);
		JsonElement properties = json.RootElement.GetProperty("Properties");
		string path = Get("TargetPath");

		if (Get("TargetFrameworks") is { Length: > 0 } frameworks && framework is null) {
			string[] all = frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			return await BuildAsync(project, all.FirstOrDefault(static name => name.StartsWith("net", StringComparison.Ordinal) && name.Contains('.') && !name.StartsWith("netstandard", StringComparison.Ordinal)) ?? all[0], cancellation).ConfigureAwait(false);
		}

		if (path.Length == 0 || !File.Exists(path)) return (null, "The project has no output assembly.");

		string[] references = json.RootElement.TryGetProperty("Items", out JsonElement items) && items.TryGetProperty("FrameworkReference", out JsonElement found) ? [.. found.EnumerateArray().Select(static item => item.GetProperty("Identity").GetString() ?? string.Empty)] : [];
		return (new Target(path, Get("TargetFrameworkIdentifier"), Path.ChangeExtension(path, ".deps.json"), references), null);

		string Get(string name) => properties.TryGetProperty(name, out JsonElement value) ? value.GetString() ?? string.Empty : string.Empty;
	}

	public static string? FirstError(string output) {
		foreach (ReadOnlySpan<char> line in output.AsSpan().EnumerateLines()) {
			int at = line.IndexOf(": error ", StringComparison.Ordinal);

			if (at < 0) continue;

			ReadOnlySpan<char> message = line[(at + ": error ".Length)..];
			int project = message.LastIndexOf(" [", StringComparison.Ordinal);
			ReadOnlySpan<char> place = Path.GetFileName(line[..at].Trim());
			return $"{place}: {(project > 0 ? message[..project] : message)}";
		}

		return null;
	}

	private async Task<AsmResult> DumpAsync(Target target, string document, int line, bool lower, string folder, CancellationToken cancellation) {
		string config = Path.Combine(folder, "runtimeconfig.json");
		string frameworks = string.Join(",", target.Frameworks.Append("Microsoft.NETCore.App").Where(static name => name.StartsWith("Microsoft.", StringComparison.Ordinal) && name.EndsWith(".App", StringComparison.Ordinal)).Distinct().Select(static name => $$"""{"name":"{{name}}","version":"11.0.0"}"""));
		await File.WriteAllTextAsync(config, $$$"""{"runtimeOptions":{"rollForward":"LatestMajor","frameworks":[{{{frameworks}}}]}}""", cancellation).ConfigureAwait(false);

		string listing = Path.Combine(folder, "jit.asm");
		string trace = Path.Combine(folder, "jit.nettrace");
		string methods = Path.Combine(folder, "methods.txt");
		List<string> arguments = ["exec", "--runtimeconfig", config];

		if (!lower && File.Exists(target.Deps)) arguments.AddRange(["--depsfile", target.Deps]);

		arguments.AddRange(["--additionalprobingpath", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages"), HelperPath, target.Path, document, line.ToString(), methods]);

		if (lower) arguments.Add("lower");

		(int exit, _, string errors) = await StartAsync(arguments, folder, lower ? null : new Dictionary<string, string> {
			["DOTNET_TieredCompilation"] = "0",
			["DOTNET_JitDisasm"] = "*",
			["DOTNET_JitDisasmWithCodeBytes"] = "1",
			["DOTNET_JitStdOutFile"] = listing,
			["DOTNET_EnableEventPipe"] = "1",
			["DOTNET_EventPipeOutputPath"] = trace,
			["DOTNET_EventPipeConfig"] = "Microsoft-Windows-DotNETRuntime:0x21010:5",
		}, cancellation).ConfigureAwait(false);

		if (exit != 0) {
			return new AsmResult([], exit switch {
				2 => "The Release build has no portable PDB.",
				3 => "There is no method at the caret.",
				_ => errors.AsSpan().Trim().IsEmpty ? $"The JIT helper exited with code {exit}." : errors.Trim(),
			});
		}

		if (lower) return new AsmResult([], null) { Lowered = await File.ReadAllLinesAsync(methods, cancellation).ConfigureAwait(false) };

		List<AsmMethod> found = ReadMethods(await File.ReadAllLinesAsync(methods, cancellation).ConfigureAwait(false));
		string text = File.Exists(listing) ? await File.ReadAllTextAsync(listing, cancellation).ConfigureAwait(false) : string.Empty;
		Attach(found, AsmListing.Split(text), trace);
		return new AsmResult(found, null);
	}

	public static List<AsmMethod> ReadMethods(ReadOnlySpan<string> lines) {
		List<AsmMethod> methods = [];

		foreach (string line in lines) {
			string[] parts = line.Split('\t');

			if (parts is ["M", var token, var type, var name, var parameters, var error]) methods.Add(new AsmMethod { Token = int.Parse(token), Type = type, Name = name, Parameters = parameters, Error = error });
			else if (parts is ["P", var offset, var source]) methods[^1].Points.Add((int.Parse(offset), int.Parse(source)));
		}

		return methods;
	}

	private static void Attach(List<AsmMethod> methods, List<(string Name, int Size, string Body)> listings, string trace) {
		Dictionary<long, AsmMethod> loaded = [];
		Dictionary<long, List<(int, int)>> maps = [];
		Dictionary<(string, string, string), AsmMethod> bySignature = [];
		List<(string Namespace, string Name, string Signature, AsmInline Inline)> inlines = [];
		bool[] used = new bool[listings.Count];

		using EventPipeEventSource source = new(trace);

		source.Clr.MethodLoadVerbose += data => {
			if (methods.Find(method => method.Token == data.MethodToken && data.MethodName == method.Name && data.MethodNamespace.StartsWith(method.Type, StringComparison.Ordinal)) is not { Listing: null } method) return;

			int index = Find(method, data.MethodSize);

			if (index < 0) index = Find(method, -1);
			if (index < 0) return;

			used[index] = true;
			method.Listing = listings[index].Body;
			loaded[data.MethodID] = method;
			bySignature[(data.MethodNamespace, data.MethodName, data.MethodSignature)] = method;
		};

		source.Clr.MethodILToNativeMap += data => {
			List<(int, int)> map = [];

			for (int i = 0; i < data.CountOfMapEntries; i++) map.Add((data.ILOffset(i), data.NativeOffset(i)));

			maps[data.MethodID] = map;
		};

		source.Clr.MethodInliningSucceeded += data => inlines.Add((data.MethodBeingCompiledNamespace, data.MethodBeingCompiledName, data.MethodBeingCompiledNameSignature, new AsmInline(Name(data.InlineeNamespace, data.InlineeName), null)));
		source.Clr.MethodInliningFailed += data => inlines.Add((data.MethodBeingCompiledNamespace, data.MethodBeingCompiledName, data.MethodBeingCompiledNameSignature, new AsmInline(Name(data.InlineeNamespace, data.InlineeName), data.FailReason)));
		source.Process();

		foreach ((long id, AsmMethod method) in loaded)
			if (maps.TryGetValue(id, out List<(int, int)>? map)) method.Map.AddRange(map);

		foreach ((string type, string name, string signature, AsmInline inline) in inlines)
			if (bySignature.TryGetValue((type, name, signature), out AsmMethod? method) && !method.Inlines.Contains(inline)) method.Inlines.Add(inline);

		int Find(AsmMethod method, int size) {
			for (int i = 0; i < listings.Count; i++)
				if (!used[i] && (size < 0 || listings[i].Size == size) && listings[i].Name.StartsWith(method.Type, StringComparison.Ordinal) && listings[i].Name.Contains(":" + method.Name, StringComparison.Ordinal)) return i;

			return -1;
		}
	}

	private static string Name(string type, string method) => $"{type.AsSpan(type.LastIndexOf('.', type.IndexOf('[') is > 0 and int generic ? generic : type.Length - 1) + 1)}.{method}";

	private async Task<(int Exit, string Output, string Errors)> StartAsync(IEnumerable<string> arguments, string directory, Dictionary<string, string>? environment, CancellationToken cancellation) {
		ProcessStartInfo start = new(LanguageServerLocator.DotnetPath(settings.DotnetPath)) {
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			WorkingDirectory = directory,
		};

		foreach (string argument in arguments) start.ArgumentList.Add(argument);

		start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
		start.Environment["DOTNET_NOLOGO"] = "1";
		start.Environment.Remove("DOTNET_STARTUP_HOOKS");

		if (environment is not null)
			foreach ((string name, string value) in environment) start.Environment[name] = value;

		using Process process = Process.Start(start)!;
		ProcessGroup.Adopt(process);

		await using CancellationTokenRegistration registration = cancellation.Register(static state => {
			try {
				((Process)state!).Kill(entireProcessTree: true);
			}
			catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) {
			}
		}, process);

		Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
		string output = await process.StandardOutput.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
		string error = await errors.ConfigureAwait(false);
		await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
		return (process.ExitCode, output, error);
	}
}
