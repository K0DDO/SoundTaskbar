namespace SoundTaskbar.Motion;

/// <summary>Owns the queue and runs scenario phase lists against a surface.</summary>
public sealed class LayoutDirector
{
	private readonly ILayoutSurface _surface;
	private readonly MotionQueue _queue;
	private int _runDepth;

	public LayoutDirector(ILayoutSurface surface)
	{
		_surface = surface;
		_queue = new MotionQueue(frame => _surface.Apply(frame), surface.Capture());
		_queue.BusyChanged += (_, _) => BusyChanged?.Invoke(this, EventArgs.Empty);
	}

	public bool IsBusy => _queue.IsBusy || _runDepth > 0;

	public LayoutFrame Current => _queue.Current;

	public event EventHandler? BusyChanged;

	public void SyncFromSurface() => _queue.SetCurrent(_surface.Capture());

	public void Snap(LayoutFrame frame)
	{
		_surface.Apply(frame);
		_queue.SetCurrent(frame);
	}

	public void Abort() => _queue.Abort();

	public async Task RunAsync(IEnumerable<IMotionPhase> phases)
	{
		_runDepth++;
		try
		{
			_queue.SetCurrent(_surface.Capture());
			await _queue.RunAsync(phases).ConfigureAwait(true);
		}
		catch (OperationCanceledException)
		{
		}
		finally
		{
			_runDepth--;
			BusyChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	public Task RunAsync(params IMotionPhase[] phases) => RunAsync((IEnumerable<IMotionPhase>)phases);
}
