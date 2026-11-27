using System;
using SoundTaskbar.Domain.Timeline;

namespace SoundTaskbar.Abstractions.Timeline;

public readonly record struct LiveSample(
	string SessionKey,
	string AppId,
	string Title,
	string Artist,
	TimeSpan Position,
	TimeSpan Duration,
	TimeSpan End,
	TimeSpan MaxSeek,
	bool Playing,
	bool IsVideo,
	bool CanSeek);

public interface ILiveStreamClassifier
{
	/// <summary>Updates sticky state from one SMTC sample. Returns <c>state.Active</c>.</summary>
	bool Observe(ref LiveDetectionState state, in LiveSample sample);
}
