namespace SoundTaskbar.Motion;

/// <summary>Serial phase runner. One clock; reusable for any layout surface.</summary>
public sealed class MotionQueue
{
	private readonly MotionContext _context;
	private readonly object _gate = new();
	private CancellationTokenSource? _cts;
	private Task? _running;
	private bool _busy;

	public MotionQueue(Action<LayoutFrame> apply, LayoutFrame initial)
	{
		_context = new MotionContext(apply, new MotionClock()) { Current = initial };
	}

	public bool IsBusy
	{
		get { lock (_gate) { return _busy; } }
	}

	public LayoutFrame Current
	{
		get { lock (_gate) { return _context.Current; } }
	}

	public event EventHandler? BusyChanged;

	public void SetCurrent(LayoutFrame frame, bool apply = false)
	{
		lock (_gate)
		{
			_context.Current = frame;
		}
		if (apply)
		{
			_context.Apply(frame);
		}
	}

	public Task RunAsync(params IMotionPhase[] phases) => RunAsync((IEnumerable<IMotionPhase>)phases);

	public async Task RunAsync(IEnumerable<IMotionPhase> phases)
	{
		var cts = new CancellationTokenSource();
		Task? previous;
		lock (_gate)
		{
			_cts?.Cancel();
			_context.Clock.Cancel();
			previous = _running;
			_cts = cts;
			_busy = true;
		}
		BusyChanged?.Invoke(this, EventArgs.Empty);

		if (previous != null)
		{
			try { await previous.ConfigureAwait(true); }
			catch (OperationCanceledException) { }
		}

		Task run = ExecuteAsync(phases, cts.Token);
		lock (_gate) { _running = run; }

		try
		{
			await run.ConfigureAwait(true);
		}
		finally
		{
			bool clear = false;
			lock (_gate)
			{
				if (_cts == cts)
				{
					_busy = false;
					_running = null;
					_cts = null;
					clear = true;
				}
			}
			if (clear)
			{
				BusyChanged?.Invoke(this, EventArgs.Empty);
			}
			cts.Dispose();
		}
	}

	public void Abort()
	{
		lock (_gate)
		{
			_cts?.Cancel();
			_context.Clock.Cancel();
		}
	}

	private async Task ExecuteAsync(IEnumerable<IMotionPhase> phases, CancellationToken token)
	{
		foreach (IMotionPhase phase in phases)
		{
			token.ThrowIfCancellationRequested();
			await phase.ExecuteAsync(_context, token).ConfigureAwait(true);
		}
	}
}
