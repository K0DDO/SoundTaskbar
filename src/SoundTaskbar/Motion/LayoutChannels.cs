namespace SoundTaskbar.Motion;

[Flags]
public enum LayoutChannels
{
	None = 0,
	Shell = 1,
	Parked = 2,
	Rail = 4,
	Name = 8,
	WidgetReveal = 16,
	Divider = 32,
	AllGeometry = Shell | Parked | Rail | Name | WidgetReveal | Divider,
}
