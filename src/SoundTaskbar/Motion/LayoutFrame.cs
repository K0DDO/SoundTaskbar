namespace SoundTaskbar.Motion;

/// <summary>Immutable layout geometry snapshot. The only values Apply should write during motion.</summary>
public readonly struct LayoutFrame : IEquatable<LayoutFrame>
{
	public double ShellWidth { get; init; }
	public double AnchorRight { get; init; }
	public double ParkedReveal { get; init; }
	public double ParkedChipTarget { get; init; }
	public double DividerReveal { get; init; }
	public double RailReveal { get; init; }
	public double NameWidth { get; init; }
	public double WidgetReveal { get; init; }

	public LayoutFrame With(
		double? shellWidth = null,
		double? anchorRight = null,
		double? parkedReveal = null,
		double? parkedChipTarget = null,
		double? dividerReveal = null,
		double? railReveal = null,
		double? nameWidth = null,
		double? widgetReveal = null) => new()
	{
		ShellWidth = shellWidth ?? ShellWidth,
		AnchorRight = anchorRight ?? AnchorRight,
		ParkedReveal = parkedReveal ?? ParkedReveal,
		ParkedChipTarget = parkedChipTarget ?? ParkedChipTarget,
		DividerReveal = dividerReveal ?? DividerReveal,
		RailReveal = railReveal ?? RailReveal,
		NameWidth = nameWidth ?? NameWidth,
		WidgetReveal = widgetReveal ?? WidgetReveal,
	};

	public static LayoutFrame Lerp(in LayoutFrame from, in LayoutFrame to, double t, LayoutChannels channels)
	{
		t = Math.Clamp(t, 0.0, 1.0);
		double anchor = !double.IsNaN(to.AnchorRight) ? to.AnchorRight : from.AnchorRight;
		return new LayoutFrame
		{
			ShellWidth = Mix(channels, LayoutChannels.Shell, from.ShellWidth, to.ShellWidth, t),
			AnchorRight = anchor,
			ParkedReveal = Mix(channels, LayoutChannels.Parked, from.ParkedReveal, to.ParkedReveal, t),
			ParkedChipTarget = Mix(channels, LayoutChannels.Parked, from.ParkedChipTarget, to.ParkedChipTarget, t),
			DividerReveal = Mix(channels, LayoutChannels.Divider, from.DividerReveal, to.DividerReveal, t),
			RailReveal = Mix(channels, LayoutChannels.Rail, from.RailReveal, to.RailReveal, t),
			NameWidth = Mix(channels, LayoutChannels.Name, from.NameWidth, to.NameWidth, t),
			WidgetReveal = Mix(channels, LayoutChannels.WidgetReveal, from.WidgetReveal, to.WidgetReveal, t),
		};
	}

	public static LayoutFrame Resolve(in LayoutFrame from, in LayoutFrame to, LayoutChannels channels) => new()
	{
		ShellWidth = channels.HasFlag(LayoutChannels.Shell) ? to.ShellWidth : from.ShellWidth,
		AnchorRight = !double.IsNaN(to.AnchorRight) ? to.AnchorRight : from.AnchorRight,
		ParkedReveal = channels.HasFlag(LayoutChannels.Parked) ? to.ParkedReveal : from.ParkedReveal,
		ParkedChipTarget = channels.HasFlag(LayoutChannels.Parked) ? to.ParkedChipTarget : from.ParkedChipTarget,
		DividerReveal = channels.HasFlag(LayoutChannels.Divider) ? to.DividerReveal : from.DividerReveal,
		RailReveal = channels.HasFlag(LayoutChannels.Rail) ? to.RailReveal : from.RailReveal,
		NameWidth = channels.HasFlag(LayoutChannels.Name) ? to.NameWidth : from.NameWidth,
		WidgetReveal = channels.HasFlag(LayoutChannels.WidgetReveal) ? to.WidgetReveal : from.WidgetReveal,
	};

	private static double Mix(LayoutChannels channels, LayoutChannels bit, double a, double b, double t) =>
		channels.HasFlag(bit) ? a + (b - a) * t : a;

	public bool Equals(LayoutFrame other) =>
		ShellWidth.Equals(other.ShellWidth)
		&& AnchorRight.Equals(other.AnchorRight)
		&& ParkedReveal.Equals(other.ParkedReveal)
		&& ParkedChipTarget.Equals(other.ParkedChipTarget)
		&& DividerReveal.Equals(other.DividerReveal)
		&& RailReveal.Equals(other.RailReveal)
		&& NameWidth.Equals(other.NameWidth)
		&& WidgetReveal.Equals(other.WidgetReveal);

	public override bool Equals(object? obj) => obj is LayoutFrame other && Equals(other);
	public override int GetHashCode() => HashCode.Combine(
		HashCode.Combine(ShellWidth, AnchorRight, ParkedReveal, ParkedChipTarget),
		HashCode.Combine(DividerReveal, RailReveal, NameWidth, WidgetReveal));
}
