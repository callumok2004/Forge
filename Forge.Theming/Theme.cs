namespace Forge.Theming;

public static class Theme
{
	public static readonly Color Foreground = Color.Parse("#c9d1dc");
	public static readonly Color DescriptionForeground = Color.Parse("#8a96aa");
	public static readonly Color DisabledForeground = Color.Parse("#4a5568");
	public static readonly Color IconForeground = Color.Parse("#8a96aa");
	public static readonly Color FocusBorder = Color.Parse("#2f6fff80");
	public static readonly Color WindowBackground = Color.Parse("#0a0d12");

	public static readonly Color EditorBackground = Color.Parse("#0d1118");
	public static readonly Color EditorForeground = Color.Parse("#c9d1dc");
	public static readonly Color CurrentLineBackground = Color.Parse("#121b2d");
	public static readonly Color DiffInsertedLineBackground = Color.Parse("#11261d");
	public static readonly Color DiffRemovedLineBackground = Color.Parse("#2a1518");
	public static readonly Color DiffInsertedTextBackground = Color.Parse("#3fd8a022");
	public static readonly Color DiffRemovedTextBackground = Color.Parse("#ff8a8a22");
	public static readonly Color SelectionBackground = Color.Parse("#1f5bff40");
	public static readonly Color SelectionHighlightBackground = Color.Parse("#5aa8ff1f");
	public static readonly Color EditorDropBackground = Color.Parse("#16203a80");
	public static readonly Color EditorGroupBorder = Color.Parse("#181e29");
	public static readonly Color TabUnfocusedActiveForeground = Color.Parse("#e6ebf2");
	public static readonly Color TabUnfocusedInactiveForeground = Color.Parse("#4a5568");
	public static readonly Color EditorFoldBackground = SelectionBackground.WithAlpha(SelectionBackground.A * 0.3f);
	public static readonly Color EditorFoldPlaceholderForeground = Color.Parse("#808080");
	public static readonly Color EditorLinkActiveForeground = Color.Parse("#4e94ce");
	public static readonly Color EditorCodeLensForeground = Color.Parse("#4a5568");
	public static readonly Color EditorInlayHintForeground = Color.Parse("#7d8aa0");
	public static readonly Color EditorInlayHintBackground = Color.Parse("#1a2232");
	public static readonly Color EditorInfoForeground = Color.Parse("#5aa8ff");
	public static readonly Color EditorHoverBorder = Color.Parse("#263149");
	public static readonly Color EditorHoverHighlightBackground = Color.Parse("#264f7840");
	public static readonly Color EditorNullHighlightBackground = Color.Parse("#e5141499");
	public static readonly Color EditorInlineValuesForeground = Color.Parse("#ffffff80");
	public static readonly Color EditorInlineValuesBackground = Color.Parse("#ffc80033");

	public static readonly Color PeekViewBorder = Color.Parse("#263149");
	public static readonly Color PeekViewTitleBackground = Color.Parse("#121722");
	public static readonly Color PeekViewTitleForeground = Color.Parse("#ffffff");
	public static readonly Color PeekViewTitleInfoForeground = Color.Parse("#ccccccb3");
	public static readonly Color PeekViewEditorBackground = Color.Parse("#0f141e");
	public static readonly Color PeekViewEditorMatchHighlight = Color.Parse("#e3b34133");
	public static readonly Color PeekViewResultBackground = Color.Parse("#121722");
	public static readonly Color PeekViewResultLineForeground = Color.Parse("#bbbbbb");
	public static readonly Color PeekViewResultFileForeground = Color.Parse("#ffffff");
	public static readonly Color PeekViewResultSelectionBackground = Color.Parse("#17305e");
	public static readonly Color PeekViewResultSelectionForeground = Color.Parse("#ffffff");
	public static readonly Color PeekViewResultMatchHighlight = Color.Parse("#e3b34133");
	public static readonly Color EditorLightBulbForeground = Color.Parse("#ffcc00");
	public static readonly Color EditorLightBulbAutoFixForeground = Color.Parse("#75beff");
	public static readonly Color WordHighlightBackground = Color.Parse("#575757b8");
	public static readonly Color WordHighlightStrongBackground = Color.Parse("#004972b8");
	public static readonly Color WordHighlightTextBackground = Color.Parse("#57575757");
	public static readonly Color CursorForeground = Color.Parse("#6fb0ff");
	public static readonly Color IndentGuide = Color.Parse("#161c27");
	public static readonly Color IndentGuideActive = Color.Parse("#2a3446");
	public static readonly Color RulerForeground = Color.Parse("#161c27");

	public static readonly Color LineNumberForeground = Color.Parse("#3a4456");
	public static readonly Color LineNumberActiveForeground = Color.Parse("#9aa7bb");

	public static readonly Color ActivityBarBackground = Color.Parse("#0a0d12");
	public static readonly Color ActivityBarForeground = Color.Parse("#6c788c");
	public static readonly Color ActivityBarActiveForeground = Color.Parse("#6fb0ff");
	public static readonly Color ActivityBarActiveBackground = Color.Parse("#16203a");
	public static readonly Color ActivityBarActiveBorder = Color.Transparent;
	public static readonly Color ActivityBarBadgeBackground = Color.Parse("#e3b341");
	public static readonly Color ActivityBarBadgeForeground = Color.Parse("#0a0d12");

	public static readonly Color BreadcrumbBackground = Color.Parse("#0d1118");
	public static readonly Color BreadcrumbForeground = Color.Parse("#5b6678");
	public static readonly Color BreadcrumbActiveForeground = Color.Parse("#9aa7bb");
	public static readonly Color BreadcrumbSelectionForeground = Color.Parse("#e6ebf2");
	public static readonly Color BreadcrumbPickerBackground = Color.Parse("#121722");
	public static readonly Color SymbolIconClassForeground = Color.Parse("#ff9800");
	public static readonly Color SymbolIconMethodForeground = Color.Parse("#b392f0");
	public static readonly Color SymbolIconFieldForeground = Color.Parse("#79b8ff");

	public static readonly Color ChromeBackground = Color.Parse("#0a0d12");
	public static readonly Color ChromeForeground = Color.Parse("#8a96aa");
	public static readonly Color ChromeBorder = Color.Parse("#181e29");
	public static readonly Color PanelBorder = Color.Parse("#181e29");
	public static readonly Color PanelBackground = Color.Parse("#0b0e14");
	public static readonly Color SidebarBackground = Color.Parse("#0f131b");
	public static readonly Color AuxiliaryBarBackground = Color.Parse("#0b0f16");
	public static readonly Color TabsBackground = Color.Parse("#090c11");

	public static readonly Color TitleBarBackground = Color.Parse("#0a0d12");
	public static readonly Color TitleBarForeground = Color.Parse("#9aa7bb");

	public static readonly Color CommandCentreBackground = Color.Parse("#10151e");
	public static readonly Color CommandCentreForeground = Color.Parse("#9aa7bb");
	public static readonly Color CommandCentreHoverBackground = Color.Parse("#141b27");
	public static readonly Color CommandCentreBorder = Color.Parse("#1f2735");
	public static readonly Color CommandCentreActiveBorder = Color.Parse("#2a3446");

	public static readonly Color ToolbarHoverBackground = Color.Parse("#5a5d5e50");
	public static readonly Color MenubarSelectionBackground = Color.Parse("#161d2b");

	public static readonly Color MenuBackground = Color.Parse("#121722");
	public static readonly Color MenuForeground = Color.Parse("#c9d1dc");
	public static readonly Color MenuBorder = Color.Parse("#263149");
	public static readonly Color MenuSelectionBackground = Color.Parse("#17305e");
	public static readonly Color MenuSelectionForeground = Color.Parse("#ffffff");
	public static readonly Color MenuSeparatorBackground = Color.Parse("#1d2638");

	public static readonly Color DebugIconStart = Color.Parse("#3fd8a0");
	public static readonly Color DebugIconPause = Color.Parse("#e3b341");
	public static readonly Color DebugIconStop = Color.Parse("#ff8a8a");
	public static readonly Color DebugIconRestart = Color.Parse("#3fd8a0");
	public static readonly Color DebugIconStep = Color.Parse("#5aa8ff");

	public static readonly Color StatusBarForeground = Foreground;
	public static readonly Color StatusBarHoverBackground = ToolbarHoverBackground;

	public static readonly Color SectionHeaderForeground = Color.Parse("#a3b0c4");
	public static readonly Color SectionHeaderBackground = Color.Parse("#0b0f16");
	public static readonly Color SidebarTitleForeground = Color.Parse("#f0f4f9");
	public static readonly Color SidebarFileForeground = Color.Parse("#d8dfea");

	public static readonly Color TabActiveBackground = Color.Parse("#0d1118");
	public static readonly Color TabActiveForeground = Color.Parse("#ffffff");
	public static readonly Color TabInactiveForeground = Color.Parse("#7d8aa0");
	public static readonly Color TabHoverForeground = Color.Parse("#e6ebf2");
	public static readonly Color TabHoverFill = Color.Parse("#15181d");
	public static readonly Color TabHoverBackground = Color.Parse("#121a28");
	public static readonly Color TabSelectedBackground = Color.Parse("#172034");
	public static readonly Color TabActiveBorderTop = Color.Transparent;
	public static readonly Color TabModifiedBorder = Color.Parse("#e3b341");
	public static readonly Color TabsBorder = Color.Parse("#1c2433");

	public static readonly Color ListHoverBackground = Color.Parse("#121a28");
	public static readonly Color ListDropBackground = Color.Parse("#383b3d");
	public static readonly Color ListHoverForeground = Color.Parse("#e6ebf2");
	public static readonly Color ListActiveSelectionBackground = Color.Parse("#17305e");
	public static readonly Color ListActiveSelectionForeground = Color.Parse("#ffffff");
	public static readonly Color ListInactiveSelectionBackground = Color.Parse("#16203a");
	public static readonly Color ListHighlightForeground = Color.Parse("#6fb0ff");
	public static readonly Color TreeIndentGuide = Color.Parse("#1a2232");
	public static readonly Color WidgetBackground = Color.Parse("#121722");
	public static readonly Color WidgetBorder = Color.Parse("#1e2738");

	public static readonly Color InputBackground = Color.Parse("#121826");
	public static readonly Color DropdownBackground = Color.Parse("#10151e");
	public static readonly Color DropdownBorder = Color.Parse("#1f2735");
	public static readonly Color DropdownForeground = Color.Parse("#c9d1dc");
	public static readonly Color InputForeground = Color.Parse("#e6ebf2");
	public static readonly Color InputBorder = Color.Parse("#1f2735");
	public static readonly Color InputPlaceholderForeground = Color.Parse("#5b6678");

	public static readonly Color ButtonBackground = Color.Parse("#1f5bff");
	public static readonly Color ProgressBarBackground = Color.Parse("#1f5bff");
	public static readonly Color ButtonHoverBackground = Color.Parse("#3a70ff");
	public static readonly Color ButtonForeground = Color.Parse("#ffffff");
	public static readonly Color ButtonSecondaryBackground = Color.Parse("#232c3b");
	public static readonly Color ButtonSecondaryHoverBackground = Color.Parse("#2c3749");
	public static readonly Color ButtonSecondaryForeground = Color.Parse("#c9d1dc");

	public static readonly Color BadgeBackground = Color.Parse("#1a2232");
	public static readonly Color BadgeForeground = Color.Parse("#9aa7bb");

	public static readonly Color SuggestForeground = Color.Parse("#c9d1dc");
	public static readonly Color SuggestSelectedForeground = Color.Parse("#ffffff");
	public static readonly Color SuggestSelectedBackground = Color.Parse("#17305e");
	public static readonly Color SuggestHighlightForeground = Color.Parse("#6fb0ff");
	public static readonly Color SuggestBorder = Color.Parse("#263149");

	public static readonly Color HoverOverlay = Color.Parse("#ffffff14");
	public static readonly Color PressedOverlay = Color.Parse("#00000033");

	public static readonly Color Accent = Color.Parse("#1f5bff");
	public static readonly Color AccentMuted = Color.Parse("#6fb0ff");
	public static readonly Color ScrollbarSlider = Color.Parse("#3a4a6a55");
	public static readonly Color ScrollbarSliderHover = Color.Parse("#3a4a6a88");
	public static readonly Color ScrollbarSliderActive = Color.Parse("#4a5d85aa");

	public static readonly Color ErrorForeground = Color.Parse("#ff8a8a");
	public static readonly Color WarningForeground = Color.Parse("#e3b341");
	public static readonly Color InfoForeground = Color.Parse("#5aa8ff");
	public static readonly Color ErrorLensErrorBackground = Color.Parse("#e454541b");
	public static readonly Color ErrorLensErrorForeground = Color.Parse("#ff6464");
	public static readonly Color ErrorLensWarningBackground = Color.Parse("#ff942f1b");
	public static readonly Color ErrorLensWarningForeground = Color.Parse("#fa973a");
	public static readonly Color ErrorLensInfoBackground = Color.Parse("#00b7e420");
	public static readonly Color ErrorLensInfoForeground = Color.Parse("#00b7e4");
	public static readonly Color GitLensTrailingLineForeground = Color.Parse("#99999959");
	public static readonly Color SuccessForeground = Color.Parse("#3fd8a0");

	public static readonly Color GitModifiedForeground = Color.Parse("#e3b341");
	public static readonly Color GitUntrackedForeground = Color.Parse("#3fd8a0");
	public static readonly Color GitIgnoredForeground = Color.Parse("#4a5568");
	public static readonly Color GitAddedForeground = Color.Parse("#3fd8a0");
	public static readonly Color GitDeletedForeground = Color.Parse("#ff8a8a");
	public static readonly Color GitModifiedSecondaryForeground = Color.Parse("#7f5f13");
	public static readonly Color GitAddedSecondaryForeground = Color.Parse("#187452");
	public static readonly Color GitDeletedSecondaryForeground = Color.Parse("#ec0000");
	public static readonly Color GitRenamedForeground = Color.Parse("#73c991");
	public static readonly Color GitConflictForeground = Color.Parse("#ff8a8a");

	public static readonly Color DebugBreakpointForeground = Color.Parse("#ff5f6d");
	public static readonly Color DebugBreakpointDisabled = Color.Parse("#4a5568");
	public static readonly Color DebugBreakpointConditional = Color.Parse("#e5a000");
	public static readonly Color DebugBreakpointLogPoint = Color.Parse("#5aa6e5");
	public static readonly Color DebugBreakpointHover = Color.Parse("#ff5f6d55");
	public static readonly Color DebugStackframeForeground = Color.Parse("#ffcc00");
	public static readonly Color DebugStackframeFocusedForeground = Color.Parse("#89d185");
	public static readonly Color DebugExecutionBackground = Color.Parse("#ffff0033");
	public static readonly Color DebugFocusedFrameBackground = Color.Parse("#7abd7a4d");
	public static readonly Color DebugToolBarBackground = Color.Parse("#121722");
	public static readonly Color DebugStatusBarBackground = Color.Parse("#0a0d12");
	public static readonly Color DebugTokenName = Color.Parse("#c586c0");
	public static readonly Color DebugTokenValue = Color.Parse("#cccccc");
	public static readonly Color DebugTokenString = Color.Parse("#ce9178");
	public static readonly Color DebugTokenBoolean = Color.Parse("#4e94ce");
	public static readonly Color DebugTokenNumber = Color.Parse("#b5cea8");
	public static readonly Color DebugTokenError = Color.Parse("#f48771");
	public static readonly Color DebugStateLabelBackground = Color.Parse("#88888844");
	public static readonly Color DebugValueChanged = Color.Parse("#569cd650");

	public static readonly Color ChartsRed = Color.Parse("#ff8a8a");
	public static readonly Color ChartsYellow = Color.Parse("#e3b341");
	public static readonly Color ChartsGreen = Color.Parse("#3fd8a0");
	public static readonly Color ChartsBlue = Color.Parse("#5aa8ff");

	public static readonly Color ProblemsErrorIcon = Color.Parse("#ff8a8a");
	public static readonly Color ProblemsWarningIcon = Color.Parse("#e3b341");
	public static readonly Color ProblemsInfoIcon = Color.Parse("#5aa8ff");

	public static readonly Color InputOptionActiveBackground = Color.Parse("#1f5bff33");
	public static readonly Color InputOptionActiveBorder = Color.Parse("#1f5bff");
	public static readonly Color InputOptionActiveForeground = Color.Parse("#e6ebf2");
	public static readonly Color InputOptionHoverBackground = Color.Parse("#5a5d5e80");
	public static readonly Color SearchResultsInfoForeground = Color.Parse("#c9d1dca6");
	public static readonly Color FindMatchHighlightBackground = Color.Parse("#e3b34226");
	public static readonly Color FindMatchBackground = Color.Parse("#e3b34155");
	public static readonly Color FindRangeHighlightBackground = Color.Parse("#3a3d4166");
	public static readonly Color TextLinkForeground = Color.Parse("#5aa8ff");
	public static readonly Color TextLinkActiveForeground = Color.Parse("#8cc4ff");
	public static readonly Color TextCodeBlockBackground = Color.Parse("#0a0a0a66");
	public static readonly Color TextPreformatForeground = Color.Parse("#9aa7bb");
	public static readonly Color TextPreformatBackground = Color.Parse("#1a2232");
	public static readonly Color SettingsHeaderForeground = Color.Parse("#e6ebf2");
	public static readonly Color SettingsModifiedItemIndicator = Color.Parse("#e3b341");
	public static readonly Color SettingsRowHoverBackground = Color.Parse("#121a28").WithAlpha(0.3f);
	public static readonly Color SettingsFocusedRowBackground = Color.Parse("#121a28").WithAlpha(0.6f);
	public static readonly Color CheckboxBackground = Color.Parse("#10151e");
	public static readonly Color CheckboxBorder = Color.Parse("#263149");
	public static readonly Color CheckboxForeground = Color.Parse("#e6ebf2");
	public static readonly Color WidgetShadow = Color.Parse("#00000099");
	public static readonly Color EditorWidgetBackground = Color.Parse("#121722");
	public static readonly Color EditorWidgetBorder = Color.Parse("#1e2738");
	public static readonly Color EditorWidgetForeground = Color.Parse("#c9d1dc");
	public static readonly Color EditorHoverBackground = EditorWidgetBackground;
	public static readonly Color EditorHoverForeground = EditorWidgetForeground;
	public static readonly Color EditorHoverStatusBarBackground = EditorHoverBackground.Lighten(0.2f);
	public static readonly Color GraphHoverAdditionsForeground = Color.Parse("#81B88B");

	public static readonly Color GraphHoverDeletionsForeground = Color.Parse("#C74E39");

	public static readonly Color HoverShadow = Color.Parse("#00000024");

	public static readonly Color MinimapSlider = Color.Parse("#ffffff14");
	public static readonly Color MinimapSliderHover = Color.Parse("#ffffff22");
	public static readonly Color MinimapSliderActive = Color.Parse("#ffffff33");
	public static readonly Color MinimapBackground = EditorBackground;
	public static readonly float MinimapForegroundOpacity = 1f;
	public static readonly Color MinimapSelectionHighlight = SelectionBackground;
	public static readonly Color MinimapFindMatchHighlight = FindMatchHighlightBackground;
	public static readonly Color MinimapSelectionOccurrenceHighlight = WordHighlightTextBackground;
	public static readonly Color MinimapErrorHighlight = Color.Parse("#ff1212b3");
	public static readonly Color MinimapWarningHighlight = WarningForeground;
	public static readonly Color MinimapInfoHighlight = EditorInfoForeground;
	public static readonly Color MinimapGutterAddedBackground = GitAddedForeground;
	public static readonly Color MinimapGutterModifiedBackground = GitModifiedForeground;
	public static readonly Color MinimapGutterDeletedBackground = GitDeletedForeground;
	public static readonly Color MinimapShadow = WidgetShadow;
}
