namespace Forge.UI.Controls;

public static class Caret
{
	public static bool Visible { get; set; } = true;

	public static Action? Restarted { get; set; }

	public static void Reset() {
		Visible = true;
		Restarted?.Invoke();
	}
}
