namespace SoundTaskbar.Motion;

using SoundTaskbar.ViewModels;

public static class LayoutShellMath
{
	public const double SoloWidth = 310.0;
	public const double LyricsRailWidth = 216.5;
	public const double PausePlayTrim = 28.0;
	public const double PlayPlayExtraTrim = 32.0;
	public const double DividerWidth = 16.5;
	public const double MinShell = 220.0;
	public const double MaxShell = 1100.0;
	public const double WidgetRevealShift = 10.0;

	public static double ClampShell(double width) => Math.Clamp(width, MinShell, MaxShell);

	public static double RightBaseWidth(RightChipBase state) => state switch
	{
		// v0.2.0 sizes: single=310, pause+play primary=282, play+play primary=250
		RightChipBase.PausedPlay => SoloWidth - PausePlayTrim,
		RightChipBase.PlayPlay => SoloWidth - PausePlayTrim - PlayPlayExtraTrim,
		_ => SoloWidth,
	};

	public static double Composite(RightChipBase state, double chipWidth) =>
		RightBaseWidth(state) + Math.Max(0.0, chipWidth) + DividerWidth;

	public static double PausePlayComposite(double parkedReveal, double chipTarget)
	{
		parkedReveal = Math.Clamp(parkedReveal, 0.0, 1.0);
		return SoloWidth + parkedReveal * (Math.Max(0.0, chipTarget) + DividerWidth - PausePlayTrim);
	}

	public static double PlayPlayComposite(double chipWidth) =>
		SoloWidth + Math.Max(0.0, chipWidth) + DividerWidth - PausePlayTrim - PlayPlayExtraTrim;

	public static double LyricsComposite(double primaryShell, double railReveal) =>
		primaryShell + LyricsRailWidth * Math.Clamp(railReveal, 0.0, 1.0);
}
