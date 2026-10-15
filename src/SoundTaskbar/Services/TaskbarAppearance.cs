using System;
using System.Windows.Media;

namespace SoundTaskbar.Services;

public sealed class TaskbarAppearance : IEquatable<TaskbarAppearance>
{
	public required Color Foreground { get; init; }

	public required Color MutedForeground { get; init; }

	public required Color ProgressTrack { get; init; }

	public required Color ProgressFill { get; init; }

	public required bool IsLight { get; init; }

	public Color? TraySample { get; init; }

	public bool Equals(TaskbarAppearance? other)
	{
		return other != null && Foreground == other.Foreground && MutedForeground == other.MutedForeground && ProgressTrack == other.ProgressTrack && ProgressFill == other.ProgressFill && IsLight == other.IsLight && TraySample == other.TraySample;
	}

	public override bool Equals(object? obj)
	{
		return Equals(obj as TaskbarAppearance);
	}

	public override int GetHashCode()
	{
		return HashCode.Combine(Foreground, MutedForeground, ProgressTrack, ProgressFill, IsLight, TraySample);
	}
}
