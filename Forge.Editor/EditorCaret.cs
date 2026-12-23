using System.Diagnostics;

namespace Forge.Editor;

public static class EditorCaret
{
	public const int BlinkIntervalMs = 500;
	private const int AnimationIterations = 20;
	private const float MoveMs = 80f;

	public static string Style { get; set; } = "line";

	public static string Blinking { get; set; } = "blink";

	public static float Width { get; set; }

	public static bool Smooth { get; set; }

	public static float WidthInPixels(float cellWidth, float scale) => Style switch {
		"block" or "block-outline" or "underline" or "underline-thin" => cellWidth,
		"line-thin" => MathF.Max(1f, MathF.Floor(scale)),
		_ => MathF.Max(1f, MathF.Floor(MathF.Min(Width > 0f ? Width : 2f, cellWidth / scale) * scale)),
	};

	public static float Phase(long since) {
		if (Blinking == "solid") return 1f;
		if (Blinking == "blink") return (long)(Stopwatch.GetElapsedTime(since).TotalMilliseconds / BlinkIntervalMs) % 2 == 0 ? 1f : 0f;

		double elapsed = Stopwatch.GetElapsedTime(since).TotalMilliseconds - BlinkIntervalMs;

		if (elapsed <= 0d || elapsed >= BlinkIntervalMs * AnimationIterations) return 1f;

		int iteration = (int)(elapsed / BlinkIntervalMs);
		float progress = (float)((elapsed / BlinkIntervalMs) - iteration);

		if (iteration % 2 == 1) progress = 1f - progress;

		(float hold, float end) = Blinking switch {
			"smooth" => (0.2f, 0.6f),
			"phase" => (0.2f, 0.9f),
			_ => (0.2f, 0.8f),
		};

		if (progress <= hold) return 1f;
		if (progress >= end) return 0f;

		return 1f - Bezier((progress - hold) / (end - hold), 0.42f, 0f, 0.58f, 1f);
	}

	public static float MoveProgress(long since) {
		float elapsed = (float)Stopwatch.GetElapsedTime(since).TotalMilliseconds / MoveMs;
		return elapsed >= 1f ? 1f : Bezier(elapsed, 0.25f, 0.1f, 0.25f, 1f);
	}

	private static float Bezier(float x, float x1, float y1, float x2, float y2) {
		float low = 0f;
		float high = 1f;
		float at = x;

		for (int i = 0; i < 12; i++) {
			if (Curve(at, x1, x2) < x) low = at;
			else high = at;

			at = (low + high) / 2f;
		}

		return Curve(at, y1, y2);
	}

	private static float Curve(float t, float a, float b) {
		float rest = 1f - t;
		return (3f * rest * rest * t * a) + (3f * rest * t * t * b) + (t * t * t);
	}
}
