using Microsoft.Extensions.DependencyInjection;

using Forge.Common.Commands;
using Forge.Common.Debug;
using Forge.Common.Editor;
using Forge.Common.Extensions;
using Forge.Common.Git;
using Forge.Common.Language;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Common.Workspace;
using Forge.Common;
using Forge.Core.Native;
using Forge.Core;
using Forge.Debug;
using Forge.Editor;
using Forge.Extensions.Discord;
using Forge.Extensions.Host;
using Forge.Extensions.TrailingSpaces;
using Forge.Git;
using Forge.Language;
using Forge.Render;
using Forge.Shell.Actions;
using Forge.Terminal;
using Forge.Theming;
using Forge.UI.Controls;
using Forge.UI.Framework;
using Forge.UI;
using Forge.Workspace;
using Forge.VSCode;

namespace Forge.Shell;

[ForgeComponent]
public sealed class ShellApplication(ForgeBuilder builder) : IForgeApplication
{
	public static void Link(IServiceCollection services) => services.AddSingleton<IForgeApplication, ShellApplication>();

	public int Run(string[] args) {
		try {
			return Boot(args);
		}
		catch (Exception exception) {
			UnexpectedErrors.ReportFatal(exception);
			return 1;
		}
	}

	private int Boot(string[] args) {
		AppIdentity.Apply();
		Thread.CurrentThread.Priority = ThreadPriority.Highest;

		if (UriLauncher.Find(args) is { } launchUri) {
			if (UriLauncher.TryForward(launchUri)) return 0;

			_pendingUris.Add(launchUri);
		}

		AppWindow.FatalHandler = UnexpectedErrors.ReportFatal;

		Settings settings = Settings.Load(UserData.SettingsPath);
		SettingsSchema.ExtensionDirectories = [Path.Combine(AppContext.BaseDirectory, "Extensions"), VSCodeExtensions.DefaultDirectory];
		WindowState windowState = WindowState.Load(UserData.WindowStatePath);

		using AppWindow window = new("Forge", 1280, 800, windowState);
		using RenderDevice device = new(window.Handle, window.ClientWidth, window.ClientHeight, window.Dpi);

		float scale = window.DpiScale * settings.ZoomFactor;

		using FontSet fonts = new(
			device.DWriteFactory,
			settings.EditorFontFamily, settings.EditorFontSize, settings.EditorLineHeight,
			settings.UiFontFamily, settings.UiFontSize,
			Metrics.FontSizeLabel,
			Path.Combine(AppContext.BaseDirectory, "Assets", "codicon.ttf"),
			scale);

		using Painter painter = new(device, fonts);

		System.Collections.Concurrent.ConcurrentQueue<Action> uiWork = new();

		using DebugService debugger = new();

		using Ambient ambient = new();

		using FileIconSet fileIcons = new(device.Factory,
			Path.Combine(AppContext.BaseDirectory, "Assets"));

		painter.FileIcons = fileIcons;

		using Image appIcon = new(device,
			Path.Combine(AppContext.BaseDirectory, "Assets", "forge-icon.bgra"));

		ApplyEditorSettings(settings, fonts);

		Forge.Extensions.Host.BuiltInContributions.RegisterGrammars();

		using Workbench workbench = new(scale) {
			ShowMinimap = settings.MinimapEnabled,
			PaintBackdrop = () => ambient.Composite(device),
		};
		workbench.TitleBar.Icon = appIcon;
		foreach (EditorGroup group in workbench.Groups) group.Minimap.Settings = MinimapSettingsFrom(settings);

		using VectorIcon? explorerIcon = VectorIcon.Load(device.Factory, Path.Combine(AppContext.BaseDirectory, "Assets", "ui", "folder.svg"));
		workbench.Auxiliary.IconLoader = path => VectorIcon.Load(device.Factory, path);
		workbench.ImageLoader = path => Path.GetExtension(path.AsSpan()) switch {
			var extension when extension.Equals(".svg", StringComparison.OrdinalIgnoreCase) => SvgImage.Load(device, path),
			var extension when extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) || extension.Equals(".png", StringComparison.OrdinalIgnoreCase) => AnimatedImage.Decode(device, path),
			_ => Image.Decode(device, path),
		};

		Forge.Language.HoverMarkdownLayout.ImageLoader = workbench.ImageLoader;

		ProcessTree processTree = new();
		workbench.ProcessExplorer = new ProcessExplorer(processTree);

		debugger.ProcessStarted += (_, _, pid) => processTree.TargetId = (uint)pid;
		debugger.SessionEnded += _ => {
			processTree.TargetId = 0;
			uiWork.Enqueue(() => workbench.TitleBar.DebugUsage = null);
		};

		using Timer resourceTimer = new(_ => {
			workbench.StatusBar.Resources = processTree.Sample();

			ResourceUsage? target = processTree.Target;
			uiWork.Enqueue(() => workbench.TitleBar.DebugUsage = target);
			window.Invalidate(workbench.StatusBarRect(device.Width, device.Height));

			if (!workbench.ProcessExplorer.IsOpen) return;

			uiWork.Enqueue(workbench.ProcessExplorer.Refresh);
			window.Invalidate();
		}, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));

		string rootPath = ResolveWorkspaceRoot(args);
		workbench.RootPath = rootPath;
		settings.LoadWorkspace(rootPath);
		workbench.Panel.WorkingDirectory = rootPath;
		workbench.Panel.DefaultProfile = settings.DefaultTerminalProfile;
		workbench.Panel.History = new TerminalHistory(UserData.TerminalHistoryPath);

		workbench.Panel.Changed += () =>
			window.Invalidate(workbench.PanelRect(device.Width, device.Height));
		workbench.Panel.Output.Append($"Workspace: {rootPath}");
		workbench.BranchName = GitWorkspaceInfo.ReadBranchName(rootPath);
		workbench.TitleBar.BranchName = workbench.BranchName;

		workbench.Sidebar.SourceControl.LoadState(UserData.WorkspaceFile(rootPath, "source-control.txt"), UserData.WorkspaceFile(rootPath, "scm-sections.json"));
		AttachRepositories();

		void AttachRepositories() {
			string closedPath = UserData.WorkspaceFile(rootPath, "closed-repositories.json");
			string parentsPath = Path.Combine(UserData.Directory, "parent-repositories.json");
			GitRepositories repositories = new(rootPath, RepositoryDiscovery.Options(settings), RepositoryDiscovery.ReadSet(closedPath), RepositoryDiscovery.ReadSet(parentsPath));
			HashSet<IGitRepository> hooked = [];

			repositories.ClosedChanged = () => RepositoryDiscovery.WriteSet(closedPath, repositories.Closed);
			workbench.Repositories = repositories;
			workbench.Sidebar.Repositories = repositories;

			void ApplyScmSettings() {
				SourceControlView view = workbench.Sidebar.SourceControl;
				view.ProviderCountBadge = Settings.Current.GetString("scm.providerCountBadge") is "auto" or "visible" ? Settings.Current.GetString("scm.providerCountBadge")! : "hidden";
				view.SelectionMode = Settings.Current.GetString("scm.repositories.selectionMode") == "single" ? "single" : "multiple";
				view.SortOrder = Settings.Current.GetString("scm.repositories.sortOrder") is "name" or "path" ? Settings.Current.GetString("scm.repositories.sortOrder")! : "discovery time";
				view.MarkStale();
			}

			ApplyScmSettings();
			Settings.Current.Changed += _ => Post(ApplyScmSettings);

			void SyncBranch() {
				workbench.BranchName = workbench.Repository?.GetBranch() ?? GitWorkspaceInfo.ReadBranchName(rootPath);
				workbench.TitleBar.BranchName = workbench.BranchName;
				workbench.Sidebar.Graph.Repository = workbench.Repository;
			}

			repositories.OnChanged(() => Post(() => {
				foreach (IGitRepository repository in repositories.GetAll()) {
					if (!hooked.Add(repository)) continue;

					repository.OnChanged(() => Post(() => {
						if (ReferenceEquals(repository, workbench.Repository)) SyncBranch();

						workbench.RefreshDiff(window.Invalidate);
						workbench.RefreshGitDiffs(window.Invalidate);
						window.Invalidate();
					}));
				}

				workbench.TrackActiveEditorRepository();
				SyncBranch();
				workbench.Sidebar.SourceControl.MarkStale();
				window.Invalidate();
			}));

			workbench.ActiveRepositoryChanged += SyncBranch;

			ThreadPool.UnsafeQueueUserWorkItem(_ => {
				repositories.Discover();
				Post(() => RepositoryDiscovery.Notify(workbench, repositories, parentsPath, window.Invalidate));
			}, null);

			workbench.ActiveDocumentChanged += () => {
				workbench.TrackActiveEditorRepository();
				workbench.RefreshDiff(window.Invalidate);

				if (workbench.ActiveDocument?.Path is { } opened && workbench.RepositoryFor(opened) is null) ThreadPool.UnsafeQueueUserWorkItem(_ => repositories.OpenFor(opened), null);
			};
			workbench.ActiveDocumentChanged += () => {
				if (workbench.Panel.ProblemsView.Scope != ErrorListScope.EntireSolution) workbench.Panel.ProblemsView.Sync();
			};
		}

		if (GitWorkspaceInfo.ReadRemote(rootPath) is { } remote) {
			workbench.TitleBar.RemoteOwner = remote.Owner;
			workbench.TitleBar.RemoteRepository = remote.Repository;
		}
		workbench.Sidebar.SetTree(new FileTree(rootPath));

		debugger.Attach(rootPath, UserData.BreakpointsPath);

		WorkspaceMemory memory = WorkspaceMemory.Load(rootPath);
		GlobalMemory global = GlobalMemory.Load(UserData.GlobalStatePath);
		global.TouchFolder(rootPath);
		debugger.RestoreWatchExpressions(memory.WatchExpressions);
		workbench.Memory = global;
		workbench.Palette.History = global.RecentCommands;
		workbench.PeekRatio = global.PeekRatio;
		workbench.PeekHeightInLines = global.PeekHeightInLines;
		workbench.FileOpened += global.TouchFile;
		workbench.Enablement = new ExtensionEnablement(global, memory);

		if (memory.DebugConfiguration is { Length: > 0 } remembered) {
			foreach (DebugConfiguration configuration in debugger.GetConfigurations()) {
				if (!string.Equals(configuration.Name, remembered, StringComparison.Ordinal)) continue;

				debugger.SelectConfiguration(remembered);
				break;
			}
		}

		debugger.ContextProvider = () => new ResolverContext(rootPath) {
			File = workbench.ActiveFilePath,
			LineNumber = (workbench.ActiveView?.CaretLine ?? 0) + 1,
			ColumnNumber = (workbench.ActiveView?.CaretColumn ?? 0) + 1,
		};

		debugger.TaskRunner = (label, commandLine, cwd, matchers, finished) => {
			ambient.Begin(AmbientSignal.Build);

			Post(() => {
				(Action<string>? lines, Action<int>? matched) = ProblemMatchers.Start(new CommandHost(workbench, window.Invalidate), matchers);

				workbench.Panel.RunTask(label, commandLine, cwd ?? rootPath, lines, exitCode => {
					matched?.Invoke(exitCode);
					ambient.End(AmbientSignal.Build, exitCode == 0);
					finished?.Invoke(exitCode);
					window.Invalidate();
				});
			});

			return true;
		};

		void Post(Action action) {
			uiWork.Enqueue(action);
			window.Invalidate();
		}

		workbench.Post = Post;

		new UnexpectedErrors(workbench, Post).Attach();

#if FORGE_DEBUG
		NativeForkCheck.Start(workbench);
#endif

		IOutputChannel gitChannel = workbench.Panel.Channel("Git");
		Git.GitProcess.Log = line => uiWork.Enqueue(() => gitChannel.AppendRaw(line));


		using Forge.Webview.WebviewHost webviews = new(window.Handle, device, Path.Combine(UserData.Directory, "webview"), Post);

		workbench.Webviews = webviews;
		workbench.Auxiliary.Webviews = webviews;
		webviews.Trace = Environment.GetEnvironmentVariable("FORGE_TRACE_WEBVIEWS") == "1";

		webviews.SetZoom(settings.ZoomFactor);

		webviews.ThemeCss = Common.Webview.WebviewTheme.BuildCss(settings.EditorFontFamily[0],
			settings.EditorFontSize);

		webviews.OnFailure(reason => {
			workbench.Panel.Channel("Extensions").Append($"Webview: {reason}");
			window.Invalidate();
		});

		webviews.OnMessage((viewId, json) => {
			if (workbench.VSCode is not { } vscode) return;

			try {
				_ = vscode.PostWebviewMessageAsync(viewId, System.Text.Json.Nodes.JsonNode.Parse(json));
			}
			catch (System.Text.Json.JsonException) {
			}
		});

		_ = new DebugConsoleSlots(workbench.Panel, debugger, action => workbench.Post(() => {
			action();
			window.Invalidate();
		}));

		bool debugging = false;

		debugger.OnStateChanged(() => {
			bool active = debugger.IsActive();

			if (active != debugging) {
				debugging = active;

				if (active) ambient.Begin(AmbientSignal.Debug);
				else ambient.End(AmbientSignal.Debug);
			}

			window.Invalidate();
		});

		void SyncLaunchControl() {
			List<string> names = [];

			foreach (DebugConfiguration configuration in debugger.GetConfigurations()) {
				names.Add(configuration.Name);
			}

			workbench.TitleBar.DebugConfigurations = names;
			workbench.TitleBar.SelectedDebugConfiguration = debugger.GetSelectedConfiguration();
			workbench.TitleBar.IsDebugging = debugger.IsActive();
			workbench.TitleBar.SelectedRunning = debugger.IsRunning(debugger.GetSelectedConfiguration());
			workbench.TitleBar.IsPaused = debugger.GetState() == DebugState.Stopped;
		}

		SyncLaunchControl();

		debugger.OnModelChanged(() => {
			SyncLaunchControl();
			window.Invalidate();
		});

		debugger.OnStateChanged(() => {
			SyncLaunchControl();
			window.Invalidate();
		});

		workbench.Sidebar.Variables.Debugger = debugger;
		workbench.Sidebar.Watch.Debugger = debugger;
		workbench.Sidebar.CallStack.Debugger = debugger;
		workbench.Sidebar.Breakpoints.Debugger = debugger;
		workbench.Sidebar.Breakpoints.RootPath = () => workbench.RootPath;
		workbench.Sidebar.Breakpoints.Open = (path, line) => workbench.GoTo(path, line, 1);

		workbench.BreakpointMarkFor = (path, line) => {
			if (debugger.FindBreakpoint(path, line) is { } breakpoint) {
				if (!breakpoint.Enabled || !debugger.AreBreakpointsActivated()) return BreakpointMark.Disabled;
				if (breakpoint.Profile == ProfilePoint.Start) return BreakpointMark.ProfileStart;
				if (breakpoint.Profile == ProfilePoint.Stop) return BreakpointMark.ProfileStop;
				if (breakpoint.LogMessage is { Length: > 0 }) return BreakpointMark.LogPoint;
				if (breakpoint.Condition is { Length: > 0 }) return BreakpointMark.Conditional;

				return debugger.IsActive() && !breakpoint.Verified
					? BreakpointMark.Unverified
					: BreakpointMark.Verified;
			}

			return BreakpointMark.None;
		};

		workbench.ExecutionTiming = debugger.GetStopTiming;

		workbench.ExecutionLineFor = path => {
			if (!debugger.IsActive() || debugger.GetState() != DebugState.Stopped) return -1;

			return debugger.GetFocusedFrame() is { SourcePath: { } source } frame &&
				string.Equals(source, path, StringComparison.OrdinalIgnoreCase)
					? frame.Line - 1
					: -1;
		};

		DebugCommands.Register(Registry, debugger);

		ViewPaneContainer.SavedStates = memory.ViewPanes;
		WorkbenchViews views = new(workbench, Post) { Refresh = window.Invalidate, SavedLocations = memory.ViewLocations };
		workbench.ActivityBar.SetCustomOrder(memory.ActivityOrder);
		workbench.ActivityBar.OrderChanged = order => memory.ActivityOrder = [.. order];
		workbench.Auxiliary.Strip.SetCustomOrder(memory.AuxiliaryOrder);
		workbench.Auxiliary.Strip.OrderChanged = order => memory.AuxiliaryOrder = [.. order];
		workbench.Views = views;
		RegisterBuiltInViews(views, workbench, Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar)), explorerIcon);

		SearchView search = workbench.Sidebar.Search;
		search.RootPath = rootPath;
		search.SavedSearches = () => global.SavedSearches;
		search.SavedSearchesChanged = global.SetSavedSearches;
		workbench.Find.SavedSearches = () => global.SavedSearches;
		workbench.Find.SavedSearchesChanged = global.SetSavedSearches;
		search.OpenEditorPaths = () => [.. workbench.AllDocuments.Select(document => document.Path).OfType<string>()];
		search.MatchOpened = (path, line, column, length, preserveFocus) => {
			workbench.OpenMatch(path, line, column, length, preview: true);

			if (preserveFocus) search.RequestFocus();

			window.Invalidate();
		};
		search.ExcludeSettings = SearchExcludes;
		search.ReplacePreviewRequested = (path, edits, line) => {
			workbench.OpenReplacePreview(path, edits, line);
			window.Invalidate();
		};
		search.ReplaceRequested = (path, edits) => {
			workbench.ReplaceInFile(path, edits);
			window.Invalidate();
		};

		ThreadPool.UnsafeQueueUserWorkItem(_ => LoadExtensions(workbench, debugger, window.Invalidate, Post), null);

		UriLauncher.Listen(uri => Post(() => {
			OpenUri(uri);
			window.Restore();
		}));

		IFileIndex index = new FileIndex(rootPath);
		workbench.QuickOpen.Attach(index);

		Registry.Register(new Command("workbench.action.pasteStackTrace", "Open Stack Trace from Clipboard", "Debug", _ => {
			string text = Clipboard.GetText();

			ThreadPool.UnsafeQueueUserWorkItem(_ => {
				List<HostLocation> locations = StackTraces.Resolve(StackTraces.Parse(text), rootPath, index.GetFiles(), File.Exists, static path => {
					try {
						return File.ReadAllLines(path);
					}
					catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
						return [];
					}
				});

				Post(() => {
					int found = locations.Count(static location => location.Path.Length > 0);

					if (found == 0) workbench.Notifications.Show(MessageSeverity.Info, "The clipboard has no stack trace that matches files in this workspace.", [], null);
					else {
						workbench.Panel.SetReferences("Stack Trace", locations, stack: true);
						HostLocation first = locations.Find(static location => location.Path.Length > 0);
						workbench.Panel.Navigate?.Invoke(first.Path, first.Line, first.Column);
					}

					window.Invalidate();
				});
			}, null);
		}));

		index.OnUpdated(() => {
			ambient.Pulse(AmbientSignal.Search, 0.55f);

			if (workbench.QuickInput.IsOpen && workbench.QuickInput.Provider == workbench.QuickOpen) Post(workbench.QuickInput.Refilter);
		});

		fileIcons.OnReady(window.Invalidate);

		window.Events.PlacementChanged += () => window.CaptureState().Save(UserData.WindowStatePath);

		bool confirmedExit = false;
		using DocumentBackups backups = new(workbench, rootPath, Post);

		window.Events.CloseRequested = () => {
			if (confirmedExit || !workbench.HasUnsaved()) return true;

			if (DocumentBackups.Enabled) {
				workbench.SaveBeforeExit();

				if (backups.Sync(wait: true)) return true;
			}

			workbench.ConfirmUnsaved([.. workbench.AllDocuments], () => {
				backups.Discard();
				confirmedExit = true;
				window.CloseWindow();
			});

			window.Invalidate();
			return false;
		};

		window.Events.AppActivated += active => {
			if (active) return;

			CaptureWorkspace(workbench, debugger, memory);
			memory.Save();

			if (Workbench.AutoSaveMode is not ("onWindowChange" or "onFocusChange")) return;

			workbench.AutoSave();
			window.Invalidate();
		};

		Timer autoSaveTimer = new(_ => Post(() => {
			if (Workbench.AutoSaveMode != "afterDelay") return;

			workbench.AutoSave();
			window.Invalidate();
		}));

		BreakpointTracker breakpoints = new(debugger.Breakpoints);
		workbench.DocumentAdded += breakpoints.Track;
		workbench.DocumentRemoved += breakpoints.Untrack;

		CaughtExceptionHints caughtExceptions = new(hints => {
			workbench.SetLineHints("exceptions", hints);
			window.Invalidate();
		});
		breakpoints.Edited += caughtExceptions.Edited;
		debugger.SessionStarted += id => uiWork.Enqueue(() => caughtExceptions.Start(id));
		debugger.SessionEnded += id => uiWork.Enqueue(() => caughtExceptions.End(id));
		debugger.ExceptionsCaught += (id, lines) => {
			uiWork.Enqueue(() => caughtExceptions.Update(id, lines));
			window.Invalidate();
		};
		workbench.DocumentSaved += document => {
			if (document.Path is { } saved) debugger.Breakpoints.CommitMoves(saved);
		};

		workbench.DocumentAdded += document => document.Buffer.Changed += (_, _) => {
			if (Workbench.AutoSaveMode == "afterDelay") autoSaveTimer.Change(Math.Max(0, Settings.Current.GetInt32("files.autoSaveDelay") ?? 1000), Timeout.Infinite);
		};

		index.StartScan();

		using WorkspaceWatcher watcher = new(rootPath, (directories, git) => {
			if (git.Count > 0 && workbench.Repositories is { } repositories) {
				repositories.RefreshFor(git);
				repositories.OpenPossible(git);
			}

			if (directories.Count > 0) Post(() => {
				workbench.Sidebar.Explorer.Reload(directories);
				workbench.ReloadExternalChanges(directories);

				foreach (string directory in directories) {
					if (!Forge.Core.WorkspaceConfig.IsConfigFolder(directory)) continue;

					debugger.ReloadConfigurations();
					Settings.Current.Reload();
					break;
				}
			});
		});

		RestoreWorkspace(workbench, memory);
		OpenInitialFiles(workbench, args);
		backups.Restore();
		UpdateTitle(window, workbench, rootPath);

		WireEvents(window, device, painter, fonts, settings, workbench, ambient, debugger, uiWork, rootPath);

		builder
			.Publish<IAppWindow>(window)
			.Publish<IRenderDevice>(device)
			.Publish<IFontSet>(fonts)
			.Publish<IFileIconSet>(fileIcons)
			.Publish<IPainter>(painter)
			.Publish<IEditorHost>(workbench)
			.Publish<IFileIndex>(index)
			.Publish<IAmbient>(ambient)
			.Publish<IDebug>(debugger);

		if (workbench.Repository is { } published) builder.Publish(published);

		if (workbench.IntelliSense is { } completion) builder.Publish<IIntelliSense>(completion);

		builder.Inject();

		AppDomain.CurrentDomain.ProcessExit += (_, _) => workbench.ExtensionHost?.UnloadAll();
		window.Events.Closed += workbench.Sidebar.SourceControl.SaveState;

		window.Show();

		try {
			return AppWindow.RunMessageLoop();
		}
		finally {
			index.Cancel();

			workbench.ExtensionHost?.UnloadAll();

			window.CaptureState().Save(UserData.WindowStatePath);
			CaptureWorkspace(workbench, debugger, memory);
			memory.Save();
			global.PeekRatio = workbench.PeekRatio;
			global.PeekHeightInLines = workbench.PeekHeightInLines;
			global.Save();
			settings.Save();
		}
	}

	private static void RegisterBuiltInViews(WorkbenchViews views, Workbench workbench, string folder, IVectorIcon? explorerIcon) {
		views.Register(new ViewContainer(Sidebar.ExplorerId, folder.Length > 0 ? folder : "Explorer", Codicon.Files, ViewLocation.Sidebar, 0) { VectorIcon = explorerIcon });
		views.Register(new ViewContainer(Sidebar.SearchId, "Search", Codicon.Search, ViewLocation.Sidebar, ActivityBar.SearchOrder));
		views.Register(new ViewContainer(Sidebar.SourceControlId, "Source Control", Codicon.SourceControl, ViewLocation.Sidebar, 20));
		views.Register(new ViewContainer(Sidebar.RunId, "Debug", Codicon.DebugAlt, ViewLocation.Sidebar, 30));
		views.Register(new ViewContainer(Sidebar.ExtensionsId, "Extensions", Codicon.Extensions, ViewLocation.Sidebar, ActivityBar.ExtensionsOrder));

		views.AddView(new ViewDescriptor("workbench.explorer.fileView", "Folders", Sidebar.ExplorerId, () => workbench.Sidebar.Explorer) {
			Actions = [
				new ViewAction("explorer.newFile", Codicon.NewFile, "New File..."),
				new ViewAction("explorer.newFolder", Codicon.NewFolder, "New Folder..."),
				new ViewAction("workbench.files.action.refreshFilesExplorer", Codicon.Refresh, "Refresh Explorer"),
				new ViewAction("workbench.files.action.collapseExplorerFolders", Codicon.CollapseAll, "Collapse Folders in Explorer"),
			],
		});
		views.AddView(new ViewDescriptor("workbench.view.search.view", "Search", Sidebar.SearchId, () => workbench.Sidebar.Search) { TitleControls = () => [.. workbench.Sidebar.Search.HeaderActions] });
		views.AddView(new ViewDescriptor("workbench.extensions.installed", "Extensions", Sidebar.ExtensionsId, () => workbench.Sidebar.Extensions) { CanToggleVisibility = false, Actions = [new ViewAction("workbench.extensions.action.checkForUpdates", Codicon.Refresh, "Check All Extensions for Updates")] });
		views.AddView(new ViewDescriptor("workbench.scm.repositories", "Repositories", Sidebar.SourceControlId, () => workbench.Sidebar.RepositoryList, -1) { HideByDefault = true });
		views.AddView(new ViewDescriptor("workbench.scm", "Changes", Sidebar.SourceControlId, () => workbench.Sidebar.SourceControl, 0) { TitleControls = () => [.. workbench.Sidebar.SourceControl.HeaderActions] });
		views.AddView(new ViewDescriptor("workbench.scm.history", "Graph", Sidebar.SourceControlId, () => workbench.Sidebar.Graph, 2) { Actions = [new ViewAction("workbench.scm.history.refresh", Codicon.Refresh, "Refresh")] });
		views.AddView(new ViewDescriptor("workbench.debug.variablesView", "Variables", Sidebar.RunId, () => workbench.Sidebar.Variables, 10) { Actions = [new ViewAction(DebugCommands.CollapseVariables, Codicon.CollapseAll, "Collapse All")] });
		views.AddView(new ViewDescriptor("workbench.debug.watchExpressionsView", "Watch", Sidebar.RunId, () => workbench.Sidebar.Watch, 20) { Actions = [new ViewAction(DebugCommands.AddWatch, Codicon.Add, "Add Expression"), new ViewAction(DebugCommands.CollapseWatch, Codicon.CollapseAll, "Collapse All"), new ViewAction(DebugCommands.RemoveAllWatch, Codicon.CloseAll, "Remove All Expressions")] });
		views.AddView(new ViewDescriptor("workbench.debug.callStackView", "Call Stack", Sidebar.RunId, () => workbench.Sidebar.CallStack, 30) { Actions = [new ViewAction(DebugCommands.CollapseCallStack, Codicon.CollapseAll, "Collapse All")] });
		views.AddView(new ViewDescriptor("workbench.debug.breakPointsView", "Breakpoints", Sidebar.RunId, () => workbench.Sidebar.Breakpoints, 40) { Actions = [new ViewAction(DebugCommands.ToggleBreakpointsActivated, Codicon.ActivateBreakpoints, "Toggle Activate Breakpoints"), new ViewAction(DebugCommands.RemoveAllBreakpoints, Codicon.CloseAll, "Remove All Breakpoints")] });
		views.ShowContainer(Sidebar.ExplorerId);
	}

	private static string ContainerFor(string? saved) => saved switch {
		null or "" or nameof(ActivityView.Explorer) => Sidebar.ExplorerId,
		nameof(ActivityView.SourceControl) => Sidebar.SourceControlId,
		nameof(ActivityView.Search) => Sidebar.SearchId,
		nameof(ActivityView.Run) => Sidebar.RunId,
		nameof(ActivityView.Extensions) => Sidebar.ExtensionsId,
		_ => saved,
	};

	private static void RestoreWorkspace(Workbench workbench, WorkspaceMemory memory) {
		workbench.ViewStates = memory.ViewStates;
		workbench.QuickOpen.History = memory.QuickOpenHistory;
		workbench.Sidebar.Search.Restore(memory.Search);
		workbench.Find.Restore(memory.Find);
		workbench.Sidebar.RestoreExpanded(memory.ExpandedFolders);
		if (memory.SidebarWidth >= Metrics.SidebarMinWidth) workbench.Sidebar.Width = memory.SidebarWidth;

		if (workbench.Views is { } views && views.LocationOf(ContainerFor(memory.SidebarView)) == ViewLocation.Sidebar) views.ShowContainer(ContainerFor(memory.SidebarView));

		workbench.ShowSidebar = memory.ShowSidebar;

		if (memory.PanelHeight > 0f) workbench.Panel.Height = memory.PanelHeight;

		workbench.Panel.EnsureDebugConsoles(memory.DebugConsoles);
		workbench.Panel.RestoreGroups(memory.PanelGroups);

		if (memory.AuxiliaryWidth >= AuxiliaryBar.MinWidth) workbench.Auxiliary.Width = memory.AuxiliaryWidth;

		workbench.Auxiliary.IsOpen = memory.AuxiliaryOpen;

		if (memory.AuxiliaryView is { Length: > 0 } auxiliaryView) {
			workbench.Auxiliary.RestoreSelection(auxiliaryView);
		}

		if (memory.PanelOpen && Enum.TryParse(memory.PanelView, out PanelView panel)) {
			workbench.Panel.Show(panel);
		}

		if (memory.EditorGrid is { } grid) {
			workbench.RestoreGrid(grid);
			return;
		}

		foreach (string path in memory.OpenFiles) {
			if (File.Exists(path)) workbench.OpenFile(path);
		}

		if (memory.ActiveFile is { Length: > 0 } active && File.Exists(active)) workbench.OpenFile(active);
	}

	private static void CaptureWorkspace(Workbench workbench, DebugService debugger, WorkspaceMemory memory) {
		memory.OpenFiles.Clear();
		memory.EditorGrid = workbench.CaptureGrid();

		foreach (Document document in workbench.AllDocuments) {
			if (document.Path is { Length: > 0 } path) memory.OpenFiles.Add(path);
		}

		workbench.CaptureViewStates();
		workbench.Sidebar.Search.Capture(memory.Search);
		workbench.Find.Capture(memory.Find);
		memory.WatchExpressions = [.. debugger.GetWatchExpressions()];
		workbench.Sidebar.CaptureExpanded(memory.ExpandedFolders);
		memory.ActiveFile = workbench.ActiveFilePath;
		memory.ShowSidebar = workbench.ShowSidebar;
		memory.SidebarWidth = workbench.Sidebar.Width;
		memory.SidebarView = workbench.Sidebar.ActiveContainer;
		memory.PanelOpen = workbench.Panel.IsOpen;
		memory.PanelView = workbench.Panel.Active.ToString();
		memory.PanelGroups = [.. workbench.Panel.SaveGroups()];
		memory.DebugConsoles = workbench.Panel.DebugConsoles.Count;
		memory.PanelHeight = workbench.Panel.Height;
		memory.AuxiliaryOpen = workbench.Auxiliary.IsOpen;
		memory.AuxiliaryWidth = workbench.Auxiliary.Width;
		memory.AuxiliaryView = workbench.Auxiliary.ActiveViewId;
		memory.DebugConfiguration = debugger.GetSelectedConfiguration();
	}

	private static readonly string[] DefaultFilesExclude = ["**/.git", "**/.svn", "**/.hg", "**/.DS_Store", "**/Thumbs.db"];
	private static readonly string[] DefaultSearchExclude = ["**/node_modules", "**/bower_components", "**/*.code-search"];

	private static IReadOnlyList<string> SearchExcludes() {
		Dictionary<string, bool> patterns = [];

		foreach (string pattern in DefaultFilesExclude) patterns[pattern] = true;
		foreach (string pattern in DefaultSearchExclude) patterns[pattern] = true;

		foreach (string key in (string[])["files.exclude", "search.exclude"]) {
			if (Settings.Current.GetRaw(key) is not System.Text.Json.Nodes.JsonObject entries) continue;

			foreach ((string pattern, System.Text.Json.Nodes.JsonNode? value) in entries) {
				if (value is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue(out bool enabled)) patterns[pattern] = enabled;
			}
		}

		List<string> result = [];

		foreach ((string pattern, bool enabled) in patterns) {
			if (enabled) result.Add(pattern);
		}

		return result;
	}

	private static string ResolveWorkspaceRoot(string[] args) {
		if (args.Length == 0 || UriLauncher.Find(args) is not null) return GlobalMemory.Load(UserData.GlobalStatePath).LastFolder() ?? Environment.CurrentDirectory;

		foreach (string argument in args) {
			if (Directory.Exists(argument)) return Path.GetFullPath(argument);

			if (File.Exists(argument)) {
				return Path.GetDirectoryName(Path.GetFullPath(argument)) ?? Environment.CurrentDirectory;
			}
		}

		return Environment.CurrentDirectory;
	}

	private static void OpenInitialFiles(Workbench workbench, string[] args) {
		foreach (string argument in args) {
			if (File.Exists(argument)) workbench.OpenFile(Path.GetFullPath(argument));
		}
	}


	private static Document? _titledDocument;
	private static bool _titledDirty;
	private static bool _titled;

	private static void UpdateTitle(AppWindow window, Workbench workbench, string rootPath) {
		Document? document = workbench.ActiveDocument;
		bool dirty = document?.IsDirty() ?? false;

		if (_titled && ReferenceEquals(document, _titledDocument) && dirty == _titledDirty) return;

		_titled = true;
		_titledDocument = document;
		_titledDirty = dirty;

		string title = WindowTitle.Format(Settings.Current.GetString("window.title"), rootPath, document?.Path, document?.IsDirty() ?? false);

		workbench.TitleBar.FolderName = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar));
		workbench.TitleBar.Title = title;
		window.SetTitle(title);
	}


	private static void ApplyEditorSettings(Settings settings, FontSet fonts) {
		fonts.ConfigureLigatures(settings.FontLigatures);
		fonts.ConfigureTerminal(settings.TerminalFontFamily, settings.TerminalFontSize, settings.TerminalLineHeight, settings.TerminalLigatures);
		Forge.Terminal.TerminalScreen.ScrollbackLimit = settings.TerminalScrollback;
		TerminalScreenPanel.CursorStyle = settings.TerminalCursorStyle;
		ColorCustomizations.Set(settings.GetRaw("workbench.colorCustomizations") as System.Text.Json.Nodes.JsonObject, settings.GetString("workbench.colorTheme"));
		TextView.AlwaysShowFoldIcons = settings.ShowFoldingControls == "always";
		TextView.NeverShowFoldIcons = settings.ShowFoldingControls == "never";
		TextView.HighlightFolds = settings.FoldingHighlight;
		EditorCaret.Blinking = settings.CursorBlinking;
		EditorCaret.Style = settings.CursorStyle;
		EditorCaret.Width = settings.CursorWidth;
		EditorCaret.Smooth = settings.CursorSmoothCaretAnimation != "off";
		SelectionHighlight.Enabled = settings.SelectionHighlight;
		SelectionHighlight.Multiline = settings.SelectionHighlightMultiline;
		SelectionHighlight.MaxLength = settings.SelectionHighlightMaxLength;
	}

	private static MinimapSettings MinimapSettingsFrom(Settings settings) => new() {
		Enabled = settings.MinimapEnabled,
		Autohide = settings.MinimapAutohide,
		Size = settings.MinimapSize,
		Side = settings.MinimapSide,
		ShowSlider = settings.MinimapShowSlider,
		Scale = settings.MinimapScale,
		RenderCharacters = settings.MinimapRenderCharacters,
		MaxColumn = settings.MinimapMaxColumn,
		ShowRegionSectionHeaders = settings.MinimapShowRegionSectionHeaders,
		ShowMarkSectionHeaders = settings.MinimapShowMarkSectionHeaders,
		MarkSectionHeaderRegex = settings.MinimapMarkSectionHeaderRegex,
		SectionHeaderFontSize = settings.MinimapSectionHeaderFontSize,
		SectionHeaderLetterSpacing = settings.MinimapSectionHeaderLetterSpacing,
	};

	private static void WireEvents(AppWindow window, RenderDevice device, IPainter painter, FontSet fonts,
		Settings settings, Workbench workbench, Ambient ambient, DebugService debugger,
		System.Collections.Concurrent.ConcurrentQueue<Action> uiWork, string rootPath) {
		DamageRegion pending = new();
		DamageRegion frameDamage = new();
		DamageRegion editorDamage = new();

		Action<PixelRect>? notePaint = null;

		bool frameRequested = false;
		int uiThread = Environment.CurrentManagedThreadId;

		void Damage(PixelRect rect) {
			if (Environment.CurrentManagedThreadId != uiThread) {
				uiWork.Enqueue(() => Damage(rect));
				window.Invalidate(new PixelRect(0, 0, 1, 1));
				return;
			}

			pending.Add(rect);
			notePaint?.Invoke(rect);

			if (frameRequested) return;

			frameRequested = true;
			window.Invalidate(new PixelRect(0, 0, 1, 1));
		}

		void Refresh() {
			UpdateTitle(window, workbench, rootPath);
			Damage(PixelRect.FromSize(device.Width, device.Height));
		}

		static KeyModifiers Modifiers() => (Win32.IsKeyDown(Win32.VkControl) ? KeyModifiers.Control : 0) | (Win32.IsKeyDown(Win32.VkShift) ? KeyModifiers.Shift : 0) | (Win32.IsKeyDown(Win32.VkMenu) ? KeyModifiers.Alt : 0);

		UiSystem ui = new(Damage, () => window.Invalidate(new PixelRect(0, 0, 1, 1)), () => workbench.Scale, Modifiers) { Fonts = fonts };

		notePaint = ui.NotePaint;

		WorkbenchPanel root = new(workbench);
		ui.Root.AddChild(root);

		if (workbench.Views is { } views) {
			views.Refresh = Refresh;
			views.WindowSize = () => (device.Width, device.Height);
			views.OverlayParent = root;
			views.ContainerShown = id => {
				if (id != Sidebar.SourceControlId) return;

				foreach (Forge.Common.Git.IGitRepository repository in workbench.Repositories?.GetAll() ?? []) repository.Refresh();
			};
			workbench.ActivityBar.ContainerSelected = views.ToggleContainer;
		}

		workbench.ActivityBar.ViewSelected = view => {
			string id = "workbench.view.extensions";

			if (workbench.ActivityBar.ActiveId == id) workbench.ShowSidebar = !workbench.ShowSidebar;
			else {
				workbench.ActivityBar.ActiveId = id;
				workbench.Sidebar.ShowContainer(Sidebar.ExplorerId);
				workbench.ShowSidebar = true;
			}

			Refresh();
		};
		ui.CommandHandler = (command, _) => workbench.RunCommand(command, new CommandHost(workbench, Refresh));


		void RefreshEditor() {
			UpdateTitle(window, workbench, rootPath);

			editorDamage.Clear();
			workbench.AddEditorDamage(editorDamage, painter, device.Width, device.Height);

			for (int i = 0; i < editorDamage.Count; i++) Damage(editorDamage[i]);
		}

		workbench.RequestFrame = Refresh;
		workbench.IntelliSense = new IntelliSense(workbench, Refresh) {
			DetailsVisibleChanged = settings.SetSuggestDetailsVisible,
			Debug = debugger,
		};

		workbench.IntelliSense.AddFeatures(new JsonSchemaFeatures(path => workbench.AllDocuments.FirstOrDefault(document => string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase))?.Buffer.GetText(), () => workbench.RootPath));

		workbench.IntelliSense.Suggest.DetailsVisible = settings.SuggestDetailsVisible;

		IntelliSense languageFeatures = workbench.IntelliSense;
		debugger.BreakpointLocation = (path, line) => languageFeatures.FeaturesFor(path) is { } features ? features.BreakpointLineAsync(path, line) : Task.FromResult<int?>(line);

		void ApplyZoom() {
			float target = window.DpiScale * settings.ZoomFactor;

			workbench.Webviews.SetZoom(settings.ZoomFactor);

			if (!fonts.Rescale(target)) return;

			workbench.Scale = target;
			workbench.ActiveView?.EnsureCaretVisible(painter.GetCode(), workbench.TextWidth,
				workbench.EditorHeight);

			Refresh();
		}

		settings.Changed += _ => {
			if (fonts.Configure(settings.EditorFontFamily, settings.EditorFontSize, settings.EditorLineHeight, settings.UiFontFamily, settings.UiFontSize)) {
				if (workbench.Webviews is Forge.Webview.WebviewHost host) host.ThemeCss = Common.Webview.WebviewTheme.BuildCss(settings.EditorFontFamily[0], settings.EditorFontSize);
			}

			workbench.ShowMinimap = settings.MinimapEnabled;
			ApplyEditorSettings(settings, fonts);
			foreach (EditorGroup group in workbench.Groups) group.Minimap.Settings = MinimapSettingsFrom(settings);
			workbench.Panel.DefaultProfile = settings.DefaultTerminalProfile;
			workbench.IntelliSense.Suggest.DetailsVisible = settings.SuggestDetailsVisible;
			ApplyZoom();
			UpdateTitle(window, workbench, rootPath);
			Refresh();
		};

		settings.Watch(uiWork.Enqueue);

		ShellContext context = new(workbench, window, device, painter, settings, debugger, rootPath) {
			Refresh = Refresh,
			RefreshEditor = RefreshEditor,
			ApplyZoom = ApplyZoom,
			Damage = Damage,
			SetCodeZoom = fonts.SetCodeZoom,
		};

		workbench.Panel.ProblemsChanged += () => workbench.Sidebar.Explorer.SetProblems(workbench.Panel.Problems, workbench.RootPath);
		workbench.Panel.ProblemsChanged += Refresh;
		workbench.Sidebar.Explorer.FileOpened = path => {
			workbench.OpenFile(path, preview: true);
			Refresh();
		};
		workbench.Sidebar.Explorer.FilePinned = path => {
			workbench.OpenFile(path, preview: false);
			Refresh();
		};
		ExplorerView explorer = workbench.Sidebar.Explorer;
		workbench.Drag.Finished = Refresh;
		explorer.FileDragged = workbench.Drag.MoveFile;
		explorer.FileDropped = accepted => {
			if (accepted) workbench.Drag.Drop();
			else workbench.Drag.Cancel();
		};
		explorer.OpenToSideRequested = path => {
			workbench.OpenToSide(path);
			Refresh();
		};
		explorer.RootPath = workbench.RootPath;
		explorer.RevealRequested = path => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + path }, UseShellExecute = false })?.Dispose();
		explorer.TerminalRequested = folder => {
			workbench.Panel.CreateTerminal(Forge.Terminal.TerminalProfiles.Default(workbench.Panel.Profiles, workbench.Panel.DefaultProfile), folder, null, show: true);

			workbench.PanelFocused = true;
			Refresh();
		};
		explorer.FindInFolderRequested = folder => {
			workbench.Views?.ShowContainer(Sidebar.SearchId);
			workbench.ShowSidebar = true;
			workbench.Sidebar.Search.FocusFolder(System.IO.Path.GetRelativePath(workbench.RootPath ?? folder, folder));
			Refresh();
		};
		explorer.CompareRequested = (original, modified) => {
			workbench.CompareFiles(original, modified);
			Refresh();
		};
		explorer.Renamed = (from, to) => {
			workbench.PathMoved(from, to);
			Refresh();
		};
		explorer.Deleted = path => {
			workbench.PathDeleted(path);
			Refresh();
		};
		workbench.Auxiliary.Activated = Refresh;

		void ToggleBreakpoint(int line) {
			if (workbench.ActiveFilePath is { Length: > 0 } path) debugger.ToggleBreakpoint(path, line);

			Refresh();
		}

		void OpenBreakpointEditor(string path, int line, BreakpointEditMode mode) => new BreakpointEditor(debugger, path, line, mode).Open(root.Editor.TextLeft, root.Editor.LineBottom(line), root.Editor.ScreenX + root.Editor.Wide - root.Editor.TextLeft);

		void ShowBreakpointMenu(int line, float x, float y) {
			if (workbench.ActiveFilePath is not { Length: > 0 } path) return;

			void Edit(BreakpointEditMode mode) => OpenBreakpointEditor(path, line, mode);

			Menu menu = new();

			if (debugger.FindBreakpoint(path, line) is { } existing) {
				menu.Add(new MenuItem("Remove Breakpoint", null, () => debugger.RemoveBreakpoint(path, existing.Line)));
				menu.Add(new MenuItem("Edit Breakpoint", null, () => Edit(existing.LogMessage is { Length: > 0 } ? BreakpointEditMode.LogMessage : existing.HitCondition is { Length: > 0 } ? BreakpointEditMode.HitCount : BreakpointEditMode.Expression)));
				menu.Add(new MenuItem(existing.Enabled ? "Disable Breakpoint" : "Enable Breakpoint", null, () => debugger.EnableOrDisableBreakpoints(!existing.Enabled, path, existing.Line)));
			}
			else {
				menu.Add(new MenuItem("Add Breakpoint", null, () => debugger.ToggleBreakpoint(path, line)));
				menu.Add(new MenuItem("Add Conditional Breakpoint...", null, () => Edit(BreakpointEditMode.Expression)));
				menu.Add(new MenuItem("Add Logpoint...", null, () => Edit(BreakpointEditMode.LogMessage)));
				menu.Add(new MenuItem("Add Profiler Start Point", null, () => debugger.AddBreakpoint(new SourceBreakpoint(path, line, Profile: ProfilePoint.Start))));
				menu.Add(new MenuItem("Add Profiler Stop Point", null, () => debugger.AddBreakpoint(new SourceBreakpoint(path, line, Profile: ProfilePoint.Stop))));
			}

			menu.Open(x, y);
			Refresh();
		}

		workbench.Find.View = () => workbench.FindGroup.ActiveView;

		workbench.Find.Revealed = found => {
			context.ScrollToMatch(found);
			RefreshEditor();
		};
		workbench.FocusEditor = () => root.Editor.RequestFocus();

		DebugStopPresenter stops = new(workbench, context, debugger, window.Handle);
		workbench.DebugStops = stops;
		workbench.Peek = new PeekPresenter(workbench, context);
		debugger.RevealSource = reveal => workbench.Post(() => stops.Reveal(reveal));
		debugger.ExceptionCleared = () => workbench.Post(stops.Clear);

		if (workbench.IntelliSense is { } languageUi) {
			languageUi.Actions.Changed = () => root.Editor.Repaint();
			languageUi.Navigation.LinkChanged = () => root.Editor.SyncLink();
		}
		workbench.RevealCaret = context.RevealCaret;
		workbench.RevealCaretCentered = context.RevealCaretCentered;
		root.Editor.RequestFocus();

		workbench.Panel.WorkspaceRoot = workbench.RootPath;
		workbench.Panel.ActiveFile = () => workbench.ActiveDocument?.Path;
		workbench.Panel.OpenFiles = () => workbench.AllDocuments.Select(static document => document.Path).OfType<string>();

		workbench.Panel.Navigate = (path, line, column) => {
			workbench.GoTo(path, line, column);
			Refresh();
		};

		workbench.Panel.OpenLink = link => {
			if (link.Target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) CommitHover.Launch(link.Target);
			else if (File.Exists(link.Target)) workbench.Panel.Navigate(link.Target, link.Line, link.Column);
			else workbench.Notifications.Show(MessageSeverity.Info, $"{link.Target} does not exist", [], null);
		};

		void ShowTabMenu(EditorGroup group, int index, float x, float y) {
			workbench.ActivateGroup(group);

			string? path = index < workbench.Documents.Count && workbench.FindPaneAt(index) is null ? workbench.Documents[index].Path : null;
			Menu menu = new();

			void Split(SplitDirection direction) {
				workbench.ActivateGroup(group);
				workbench.Activate(index);
				workbench.SplitEditor(direction);
				Refresh();
			}

			menu.Add(new MenuItem("Close", "workbench.action.closeActiveEditor", () => workbench.CloseEditor(index)));
			menu.Add(new MenuItem("Close Others", "workbench.action.closeOtherEditors", () => workbench.CloseOthers(index)));
			menu.Add(new MenuItem("Close to the Right", "workbench.action.closeEditorsToTheRight", index < workbench.Documents.Count - 1 ? () => workbench.CloseToTheRight(index) : null));
			menu.Add(new MenuItem("Close Saved", "workbench.action.closeUnmodifiedEditors", workbench.CloseSaved));
			menu.Add(new MenuItem("Close All", "workbench.action.closeAllEditors", workbench.CloseAll));
			menu.AddSeparator();
			menu.Add(new MenuItem("Copy Path", "copyFilePath", path is null ? null : () => Clipboard.SetText(path)));
			menu.Add(new MenuItem("Copy Relative Path", "copyRelativeFilePath", path is null ? null : () => Clipboard.SetText(workbench.RootPath is { } root ? Path.GetRelativePath(root, path) : path)));
			menu.AddSeparator();
			menu.Add(new MenuItem("Reveal in File Explorer", "revealFileInOS", path is null ? null : () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })));
			menu.Add(new MenuItem("Reveal in Explorer View", null, path is null ? null : () => {
				workbench.Views?.ShowContainer(Sidebar.ExplorerId);
				workbench.Sidebar.Explorer.Reveal(path);
			}));
			menu.AddSeparator();
			menu.Add(new MenuItem("Split Up", "workbench.action.splitEditorUp", () => Split(SplitDirection.Up)));
			menu.Add(new MenuItem("Split Down", "workbench.action.splitEditorDown", () => Split(SplitDirection.Down)));
			menu.Add(new MenuItem("Split Left", "workbench.action.splitEditorLeft", () => Split(SplitDirection.Left)));
			menu.Add(new MenuItem("Split Right", "workbench.action.splitEditorRight", () => Split(SplitDirection.Right)));
			menu.Open(x, y);
			Refresh();
		}

		workbench.ConfigureGroups(group => {
			group.Minimap.Settings = MinimapSettingsFrom(settings);
			group.Lenses.Post = workbench.Post;
			group.Lenses.Changed = Refresh;

			group.Tabs.Activated = index => {
				workbench.ActivateGroup(group);
				workbench.Activate(index);
				workbench.RestoreEditorFocus();
				Refresh();
			};

			group.Tabs.Closed = index => {
				workbench.CloseEditor(group, index);
				Refresh();
			};

			group.Tabs.Pinned = index => {
				workbench.ActivateGroup(group);
				workbench.Pin(index);
				Refresh();
			};

			group.Tabs.ContextMenu = (index, x, y) => ShowTabMenu(group, index, x, y);

			group.Tabs.DragMoved = (index, x, y) => workbench.Drag.MoveTab(group, index, x, y);
			group.Tabs.Dropped = workbench.Drag.Drop;
			group.Tabs.DragCancelled = workbench.Drag.Cancel;

			group.Breadcrumbs.FileChosen = path => {
				workbench.ActivateGroup(group);
				workbench.OpenFile(path);
				workbench.RestoreEditorFocus();
				Refresh();
			};

			group.Breadcrumbs.SymbolChosen = symbol => {
				workbench.ActivateGroup(group);

				if (group.ActiveFilePath is { } path) workbench.GoTo(path, symbol.Line, symbol.Column);

				workbench.RestoreEditorFocus();
				Refresh();
			};

			float previewedFrom = 0f;

			group.Breadcrumbs.PickerOpened = () => previewedFrom = group.ActiveView?.ScrollY ?? 0f;

			group.Breadcrumbs.SymbolPreviewed = symbol => {
				if (group.ActiveView is { } view) view.RevealLineInCenterIfOutsideViewport(symbol.Line - 1, view.LastLineHeight, view.LastViewportHeight);

				Refresh();
			};

			group.Breadcrumbs.PickerClosed = picked => {
				if (!picked) {
					group.ActiveView?.SetScrollY(previewedFrom);
					workbench.RestoreEditorFocus();
				}

				Refresh();
			};

			group.Content.Changed = RefreshEditor;
			group.Content.Pressed = Refresh;
			group.Content.WheelZooms = () => settings.MouseWheelZoom;
			group.Content.ZoomRequested = step => context.ZoomEditor(step);
			group.Content.Typed = context.RevealCaret;
			group.Content.BreakpointToggled = ToggleBreakpoint;
			group.Content.BreakpointMenu = ShowBreakpointMenu;
		});

		Registry.Register(new Command(DebugCommands.AddWatch, "Add Expression", "Debug", _ => workbench.Sidebar.Watch.Add()));
		Registry.Register(new Command(DebugCommands.CollapseWatch, "Collapse All", "Debug", _ => workbench.Sidebar.Watch.CollapseAll()));
		Registry.Register(new Command(DebugCommands.CollapseVariables, "Collapse All", "Debug", _ => workbench.Sidebar.Variables.CollapseAll()));
		Registry.Register(new Command(DebugCommands.CollapseCallStack, "Collapse All", "Debug", _ => workbench.Sidebar.CallStack.CollapseAll()));

		GitCommands.Register(Registry, context);
		_ = new GitHubCommands(workbench, Registry, workbench.Memory!, context.Refresh);
		WorkbenchCommands.Register(Registry, context);
		EditorCommands.Register(Registry, context);
		InputCommands.Register(Registry, context);
		DeveloperCommands.Register(Registry, ui);

		ui.KeybindingLookup = id => Registry.Find(id)?.GetKeybinding();
		ui.EnabledLookup = id => Registry.Find(id)?.IsEnabled() ?? false;

		IFrameStats stats = new FrameStats();
		workbench.FrameStats = stats;


		window.HitTestTitleBar = (x, y) => {
			workbench.TitleBar.IsMaximized = window.IsMaximized;
			return workbench.TitleBar.HitTest(x, y);
		};

		const nuint caretTimerId = 1;
		const nuint settleTimerId = 3;
		const nuint ambientTimerId = 4;
		const uint ambientIntervalMs = 16;

		window.StartTimer(caretTimerId, Math.Max(100u, AppWindow.CaretBlinkMs));
		Caret.Restarted = () => window.StartTimer(caretTimerId, Math.Max(100u, AppWindow.CaretBlinkMs));

		window.StartTimer(settleTimerId, 5000u);
		window.StartTimer(ambientTimerId, ambientIntervalMs);

		long ambientStamp = System.Diagnostics.Stopwatch.GetTimestamp();

		void SyncWebviews() {
			AuxiliaryBar bar = workbench.Auxiliary;

			if (workbench.AuxiliaryWidth <= 0f || bar.Active is not { } entry) {
				if (bar.ShownViewId is { } hidden) {
					_ = workbench.VSCode?.SetWebviewVisibilityAsync(hidden, false) ?? Task.CompletedTask;
					bar.ShownViewId = null;
				}

				workbench.Webviews.HideAll();
				return;
			}

			if (bar.HtmlFor(entry.ViewId) is not { Length: > 0 } html) {
				if (!bar.ClaimResolve(entry.ViewId) || workbench.VSCode is not { } vscode) return;

				bar.Status = "Loading view...";

				_ = vscode.ResolveWebviewAsync(entry.ViewId, entry.Title, entry.Directory)
					.ContinueWith(task => {
						if (task.Result is not { Length: > 0 } resolved) return;

						uiWork.Enqueue(() => {
							bar.SetHtml(entry.ViewId, resolved);
							bar.Status = null;
						});

						window.Invalidate();
					}, TaskScheduler.Default);

				return;
			}

			if (bar.ContentBounds is not { Right: > 0, Bottom: > 0 } bounds) return;

			if (string.Equals(bar.ShownViewId, entry.ViewId, StringComparison.Ordinal)) {
				workbench.Webviews.SetBounds(entry.ViewId, bounds);
				return;
			}

			if (bar.ShownViewId is { } previous) {
				workbench.Webviews.Hide(previous);
				_ = workbench.VSCode?.SetWebviewVisibilityAsync(previous, false) ?? Task.CompletedTask;
			}

			bar.ShownViewId = entry.ViewId;
			_ = workbench.VSCode?.SetWebviewVisibilityAsync(entry.ViewId, true) ?? Task.CompletedTask;
			bar.Status = null;
			workbench.Webviews.Show(entry.ViewId, html, entry.Directory, bounds, entry.ExtensionId);
		}

		bool windowActive = true;
		window.Events.AppActivated += active => windowActive = active;

		void AmbientTick() {
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			float delta = (float)((now - ambientStamp) / (double)System.Diagnostics.Stopwatch.Frequency);
			ambientStamp = now;

			ui.RunFrame(delta);

			SyncWebviews();
			workbench.ExtensionSync?.Tick();

			while (uiWork.TryDequeue(out Action? work)) {
				try {
					work();
				}
				catch (Exception exception) when (exception is InvalidOperationException or IOException) {
					workbench.Panel.Output.Append($"Debug UI update failed: {exception.Message}", OutputLevel.Error);
				}
				catch (Exception exception) when (AppWindow.ErrorHandler?.Invoke(exception) == true) {
				}
			}

			if (ambient.Tick(delta)) ambient.Damage(window.Invalidate, device.Width, device.Height);

			if (workbench.Panel.TakeDirty()) workbench.Panel.Repaint();

			if (workbench.FocusedView is not { } view) return;

			PixelRect caret = windowActive && (ui.GetFocus() is null or EditorContent) ? view.TickCaret(painter.GetCode()) : view.HideCaret();

			if (!caret.IsEmpty) Damage(caret);
		}

		window.Events.Timer += id => {
			if (id == ambientTimerId) {
				AmbientTick();
				return;
			}

			if (id == settleTimerId) {
				window.StopTimer(settleTimerId);

				System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
					System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;

				GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
				return;
			}

			if (id != caretTimerId ) return;

			Caret.Visible = !Caret.Visible;
		};

		string? lastRenderFailure = null;

		bool rendering = false;

		window.Events.Render += windowsDamage => {
			if (rendering) return;

			rendering = true;

			try {
				RenderFrame(windowsDamage);
			}
			finally {
				rendering = false;

				if (!pending.IsEmpty) {
					frameRequested = true;
					window.Invalidate(new PixelRect(0, 0, 1, 1));
				}
			}
		};

		void RenderFrame(PixelRect windowsDamage) {
			frameRequested = false;
			PixelRect surface = PixelRect.FromSize(device.Width, device.Height);

			if (!pending.Bounds().Contains(windowsDamage)) pending.Add(windowsDamage);

			if (!pending.IsEmpty && workbench.ShowFrameStats) pending.Add(workbench.FrameStatsOverlay.AbsoluteBounds);

			frameDamage.Clear();
			frameDamage.Add(pending);
			pending.Clear();

			long surfaceArea = (long)surface.Width * surface.Height;

			stats.BeginFrame(surfaceArea > 0 ? (double)frameDamage.Area() / surfaceArea : 1.0);

			if (frameDamage.IsEmpty) {
				stats.EndFrame();
				return;
			}

			workbench.UpdateBeforeFrame();
			root.SyncLegacyLayout(device.Width, device.Height);
			ui.Layout(device.Width, device.Height);

			ambient.Prepare(device);

			device.BeginDraw();

			for (int pass = 0; pass < frameDamage.Count; pass++) {
				PixelRect repaint = frameDamage[pass].Intersect(surface);

				if (repaint.IsEmpty || !device.BeginPass(repaint.Left, repaint.Top, repaint.Right, repaint.Bottom)) continue;

				painter.BeginFrame(repaint);
				painter.PushClip(repaint.Left, repaint.Top, repaint.Width, repaint.Height);

				device.Clear(Theme.EditorBackground);

				try {
					ui.Paint(painter, repaint);
				}
				catch (Exception exception) {
					painter.UnwindClips();

					string message = exception.ToString();

					if (message != lastRenderFailure) {
						lastRenderFailure = message;
						workbench.Panel.Output.Append($"Render failed: {message}", OutputLevel.Error);
					}
				}

				painter.PopClip();
				device.EndPass();
			}

			device.EndDraw();

			if (ambient.LastFailure is { } ambientFailure && ambientFailure != lastRenderFailure) {
				lastRenderFailure = ambientFailure;
				workbench.Panel.Output.Append($"Ambient background failed: {ambientFailure}", OutputLevel.Error);
			}

			if (device.LastFailure is { } failure && failure != lastRenderFailure) {
				lastRenderFailure = failure;
				workbench.Panel.Output.Append($"Direct2D dropped a frame: {failure}", OutputLevel.Error);
			}

			painter.EndFrame();

			stats.EndFrame();
		}

		window.Events.Resized += (width, height) => {
			device.Resize(width, height, window.Dpi);

			workbench.TitleBar.IsMaximized = window.IsMaximized;

			if (rendering) {
				window.Invalidate();
				return;
			}

			rendering = true;

			try {
				pending.Add(PixelRect.FromSize(device.Width, device.Height));
				RenderFrame(PixelRect.FromSize(device.Width, device.Height));
			}
			finally {
				rendering = false;
			}
		};

		window.Events.DpiChanged += _ => ApplyZoom();

		window.Events.TitleBarMouseMove += (x, y) => ui.InternalCursorMoved(x, y);
		window.Events.TitleBarMouseLeave += ui.InternalCursorExited;
		window.Events.PointerLeftClient += ui.DismissPopups;

		window.Events.MouseWheel += (delta, x, _) => {
			if (ui.InternalMouseWheeled(delta, x, LastMouseY) || !Win32.IsKeyDown(Win32.VkControl)) return;

			settings.AdjustZoom(delta > 0 ? 0.2f : -0.2f);
			ApplyZoom();
		};

		window.Events.MouseHorizontalWheel += (delta, x, _) => {
			TextView? target = workbench.ActiveDiff is { } diff && diff.IsInOriginal(x) ? diff.Original : workbench.ActiveView;
			target?.ScrollByHorizontalWheel(delta, painter.GetCode().GetCellWidth());
			RefreshEditor();
		};

		nint arrowCursor = AppWindow.SystemCursor(Win32.IdcArrow);
		nint beamCursor = AppWindow.SystemCursor(Win32.IdcIBeam);
		nint handCursor = AppWindow.SystemCursor(Win32.IdcHand);
		nint resizeWidthCursor = AppWindow.SystemCursor(Win32.IdcSizeWestEast);
		nint resizeHeightCursor = AppWindow.SystemCursor(Win32.IdcSizeNorthSouth);

		window.Cursor = arrowCursor;

		ui.CursorChanged = code => window.Cursor = ui.GetMouseOver() is WebviewSurface && workbench.Webviews.GetCursor() is not 0 and nint webCursor ? webCursor : code switch {
			CursorCode.IBeam => beamCursor,
			CursorCode.Hand => handCursor,
			CursorCode.SizeWestEast => resizeWidthCursor,
			CursorCode.SizeNorthSouth => resizeHeightCursor,
			_ => arrowCursor,
		};

		workbench.Webviews.OnCursorChanged(() => {
			if (ui.GetMouseOver() is WebviewSurface) window.Cursor = workbench.Webviews.GetCursor();
		});

		root.Resized = Refresh;

		window.Events.MouseMove += (x, y) => {
			LastMouseX = x;
			LastMouseY = y;

			if (!ui.InternalCursorMoved(x, y)) window.Cursor = arrowCursor;
		};

		window.Events.MouseDown += (button, x, y) => {
			if (button is MouseButton.Back or MouseButton.Forward) {
				if (Settings.Current.GetBoolean("workbench.editor.mouseBackForwardToNavigate") ?? true) workbench.RunCommand(button == MouseButton.Back ? "workbench.action.navigateBack" : "workbench.action.navigateForward", context.Host);

				return;
			}

			if (workbench.Auxiliary.ShownViewId is not null && !workbench.Auxiliary.ContentBounds.Contains(new PixelRect(x, y, x + 1, y + 1))) workbench.Webviews.ReleaseFocus();

			if (ui.InternalMousePressed(button, x, y)) return;

			workbench.IntelliSense?.Dismiss();
			workbench.PanelFocused = false;
		};

		window.Events.MouseUp += (button, x, y) => {
			if (button is not (MouseButton.Back or MouseButton.Forward)) ui.InternalMouseReleased(button, x, y);
		};

		ui.KeyFallback = (key, modifiers) => {
			if (Registry.Resolve(key, (modifiers & KeyModifiers.Control) != 0, (modifiers & KeyModifiers.Shift) != 0, (modifiers & KeyModifiers.Alt) != 0) is not { } command) return false;

			workbench.RunCommand(command.GetId(), context.Host);
			return true;
		};

		window.Events.CharacterTyped += character => {
			if (character < ' ' || character == 0x7F || Win32.IsKeyDown(Win32.VkControl)) return;

			Caret.Reset();
			ui.InternalKeyTyped(character);
		};

		window.Events.KeyDown += key => {
			Caret.Reset();
			ui.InternalKeyCodePressed(key, Modifiers());
		};
	}

	private static void LoadExtensions(Workbench workbench, IDebug debugger, Action refresh, Action<Action> post) {
		CommandHost host = new(workbench, refresh);

		ExtensionEnablement enablement = workbench.Enablement ?? throw new InvalidOperationException("Extension enablement is not ready.");
		ExtensionHost extensions = new(Settings.Current, BuiltInExtensions.All) { Views = workbench.Views, Debug = debugger, IsEnabled = enablement.IsEnabled };
		workbench.ExtensionHost = extensions;

		int built = extensions.RegisterAll(Registry);

		TrailingSpacesExtension trailing = BuiltInExtensions.Get<TrailingSpacesExtension>();

		workbench.TrailingSpaces = trailing;
		workbench.Presence = BuiltInExtensions.Get<DiscordPresenceExtension>();

		workbench.WillSave = text => {
			if (!trailing.TrimOnSave) return null;

			List<TrailingRange> ranges =
				TrailingSpacesExtension.Find(text, skipLine: workbench.ActiveView?.CaretLine, includeEmptyLines: true);

			return ranges.Count == 0 ? null : TrailingSpacesExtension.Apply(text, ranges);
		};

		workbench.Panel.Output.Append($"Extensions: {BuiltInExtensions.All.Count} built in, {built} commands");

		extensions.Startup(host);
		workbench.FileOpened += path => extensions.FileOpened(host, path);
		workbench.CommandInvoked += id => extensions.CommandInvoked(host, id);

		foreach (Document document in workbench.AllDocuments.ToArray())
			if (document.Path is { } opened) extensions.FileOpened(host, opened);

		workbench.Panel.Output.Append($"Extensions: {extensions.Active().Count} activated");

		IExtensionRegistry registry = new ExtensionRegistry();
		registry.ScanDirectory(UserData.ExtensionsDirectory);

		workbench.Extensions = registry;

		if (registry.All().Count > 0) {
			workbench.Panel.Output.Append(
				$"Extensions: {registry.All().Count} installed, " +
				$"{registry.RequiringHost().Count()} needing an extension host");
		}

		ExtensionCatalog catalog = new(enablement, extensions, host, post, !string.IsNullOrEmpty(workbench.RootPath)) { PermissionStore = Permissions };
		workbench.Catalog = catalog;

		Registry.Register(new Command("workbench.extensions.action.checkForUpdates", "Check for Extension Updates", "Extensions", _ => {
			if (!catalog.IsCheckingAll) Task.Run(() => catalog.CheckForUpdatesAsync(null));
		}));

		StartVSCodeBridge(workbench, host, post, refresh);

		post(() => {
			catalog.Bridge = workbench.VSCode;
			workbench.Sidebar.Extensions.ImageLoader = workbench.ImageLoader;
			workbench.Sidebar.Extensions.Post = post;
			workbench.Sidebar.Extensions.OpenDetails = id => OpenExtensionDetails(workbench, catalog, id, refresh, post);
			workbench.Sidebar.Extensions.Catalog = catalog;
			workbench.Sidebar.Extensions.ShowQuickPick = (placeholder, items, picked) => workbench.QuickInput.Show(new Commands.ListQuickPick(placeholder, items, picked));
			refresh();
		});
	}

	internal static void OpenExtensionDetails(Workbench workbench, ExtensionCatalog catalog, string id, Action refresh, Action<Action> post) {
		ExtensionEditorPane.ImageLoader ??= workbench.ImageLoader;

		if (workbench.FindPane(ExtensionEditorPane.PaneId) is ExtensionEditorPane existing) existing.Show(id);

		ExtensionEditorPane pane = workbench.FindPane(ExtensionEditorPane.PaneId) as ExtensionEditorPane ?? new ExtensionEditorPane(id, catalog) { OpenLink = OpenLink, Post = post };
		workbench.OpenPane(pane);
		refresh();
	}

	private static void OpenLink(string href) {
		if (!Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) return;

		try {
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException) {
		}
	}

	private static void StartVSCodeBridge(Workbench workbench, CommandHost host, Action<Action> post, Action refresh) {
		VSCodeBridge bridge = new(Registry, host) { TraceWebviews = Environment.GetEnvironmentVariable("FORGE_TRACE_WEBVIEWS") == "1" };
		if (workbench.Enablement is { } enablement) bridge.IsEnabled = enablement.IsEnabled;

		bridge.Permissions = Permissions;
		bridge.WorkspacePath = workbench.RootPath;
		workbench.VSCode = bridge;

		bridge.ViewsChanged = () => post(() => workbench.Auxiliary.SetViews(bridge.WebviewViews));

		bridge.WebviewHtmlChanged = (viewId, html) => post(() => {
			workbench.Auxiliary.SetHtml(viewId, html);

			if (string.Equals(workbench.Auxiliary.ShownViewId, viewId, StringComparison.Ordinal)) {
				workbench.Auxiliary.ShownViewId = null;
			}
		});

		bridge.WebviewMessage = (viewId, json) => post(() => workbench.Webviews.PostMessage(viewId, json));

		HostState State() => new() {
			WorkspacePath = workbench.RootPath,
			ActiveEditor = EditorStateFor(workbench),
			Configuration = Settings.Current.Snapshot(),
		};

		Settings.Current.Changed += _ => post(() => bridge.Notify("host/state", new System.Text.Json.Nodes.JsonObject { ["configuration"] = Settings.Current.Snapshot() }));

		ExtensionHostSync sync = new(workbench, bridge, post, refresh);
		bridge.ContextChanged = () => post(() => workbench.SyncEditorActions());

		bridge.Start(
			Path.Combine(UserData.Directory, "vscode-storage"),
			State(),
			VSCodeExtensions.DefaultDirectory);

		bool restarting = false;
		List<long> crashes = [];

		workbench.RestartExtensionHost = () => {
			if (restarting) return;

			restarting = true;
			sync.Reset();
			workbench.Auxiliary.Reset();
			_ = bridge.RestartAsync(State()).ContinueWith(_ => post(() => {
				restarting = false;
				sync.Start();
				workbench.SyncEditorActions();
				refresh();
			}), TaskScheduler.Default);
		};

		bridge.Crashed = _ => post(() => {
			long now = Environment.TickCount64;
			crashes.RemoveAll(crash => now - crash > CrashWindow);
			crashes.Add(now);

			if (crashes.Count < CrashLimit) {
				Channels.Get("Forge").Append("The extension host terminated unexpectedly. Restarting...");
				workbench.RestartExtensionHost?.Invoke();
			}
			else workbench.Notifications.Show(MessageSeverity.Error, "Extension host terminated unexpectedly 3 times within the last 5 minutes.", ["Restart Extension Host"], choice => {
				if (choice == 0) workbench.RestartExtensionHost?.Invoke();
			});
		});

		post(() => {
			workbench.ExtensionSync = sync;
			sync.Start();
			_uriBridge = bridge;

			foreach (string uri in _pendingUris) OpenUri(uri);

			_pendingUris.Clear();
		});
	}

	private static readonly ExtensionPermissions Permissions = new(ExtensionPermissions.DefaultPath);

	private const int CrashLimit = 3;
	private const long CrashWindow = 5 * 60 * 1000;

	private static readonly List<string> _pendingUris = [];
	private static VSCodeBridge? _uriBridge;

	private static void OpenUri(string uri) {
		if (_uriBridge is not { } bridge) {
			_pendingUris.Add(uri);
			return;
		}

		_ = bridge.RequestAsync("host/openUri", new System.Text.Json.Nodes.JsonObject { ["uri"] = uri });
	}

	private static HostEditor? EditorStateFor(Workbench workbench) {
		if (workbench.ActiveDocument?.Path is not { } path || workbench.ActiveView is not { } view) return null;

		return new HostEditor(path, view.CaretLine, view.CaretColumn, view.CaretLine, view.CaretColumn);
	}



	private static int LastMouseX { get; set; }

	private static int LastMouseY { get; set; }
}
