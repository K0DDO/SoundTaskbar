using System;

namespace SoundTaskbar.Abstractions;

public sealed class LyricsLineChangingEventArgs : EventArgs
{
	public static LyricsLineChangingEventArgs Full { get; } = new(animateNext: true);

	public static LyricsLineChangingEventArgs CurrentOnly { get; } = new(animateNext: false);

	public LyricsLineChangingEventArgs(bool animateNext)
	{
		AnimateNext = animateNext;
	}

	/// <summary>
	/// When false, only the main lyrics line morphs (♪/3/2/1); the preview line stays put.
	/// </summary>
	public bool AnimateNext { get; }
}
