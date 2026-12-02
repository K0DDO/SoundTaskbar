namespace SoundTaskbar.Services;

/// <summary>
/// Host geometry for the taskbar child window.
/// When <see cref="SplitCentered"/> is true, media sits left of Start and Discord left of the tray.
/// </summary>
public readonly record struct TaskbarLayout(
	double DpiScale,
	double WindowWidth,
	double WindowHeight,
	double WidgetLeft,
	double WidgetWidth,
	double TrayWidth,
	bool SplitCentered,
	double DiscordLeft,
	double DiscordWidth);
