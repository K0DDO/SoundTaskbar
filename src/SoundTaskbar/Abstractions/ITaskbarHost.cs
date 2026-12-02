using System;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

public interface ITaskbarHost : IDisposable
{
	/// <summary>Media chip strip width in DIP (0 = no media region).</summary>
	double DesiredMediaWidthDip { get; set; }

	/// <summary>Discord strip width in DIP (0 = no Discord region).</summary>
	double DesiredDiscordWidthDip { get; set; }

	/// <summary>
	/// Backward-compatible total width setter: writes media width and clears the Discord slot
	/// (call sites that still push a combined shell should prefer the split setters).
	/// </summary>
	double DesiredWidgetWidthDip { get; set; }

	double RevealFraction { get; set; }

	event EventHandler<TaskbarLayout>? LayoutChanged;

	void FlushRegion();

	void Start();
}
