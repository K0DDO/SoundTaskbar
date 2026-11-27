using System;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

public interface ITaskbarHost : IDisposable
{
	double DesiredWidgetWidthDip { get; set; }

	double RevealFraction { get; set; }

	event EventHandler<TaskbarLayout>? LayoutChanged;

	void FlushRegion();

	void Start();
}