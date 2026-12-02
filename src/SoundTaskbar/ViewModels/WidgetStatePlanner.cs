using SoundTaskbar.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SoundTaskbar.ViewModels;

/// <summary>
/// The only place that translates selected media sessions into visible widget slots.
/// It never returns more than two chips.
/// </summary>
public static class WidgetStatePlanner
{
	public const int MaxVisibleChips = 2;

	public static MediaSessionSnapshot? SelectSide(
		IEnumerable<MediaSessionSnapshot> sessions,
		string primaryKey,
		MediaSessionSnapshot? preferred = null)
	{
		if (preferred is { HasSession: true }
			&& !string.Equals(preferred.SessionKey, primaryKey, StringComparison.Ordinal))
		{
			return preferred;
		}

		return sessions
			.Where(s => s.HasSession
				&& s.IsParkable
				&& !string.Equals(s.SessionKey, primaryKey, StringComparison.Ordinal))
			.OrderByDescending(s => s.IsPlaying)
			.ThenByDescending(s => s.Artwork != null)
			.FirstOrDefault();
	}

	public static WidgetState Plan(
		MediaSessionSnapshot? primary,
		MediaSessionSnapshot? side,
		bool lyricsMode,
		bool videoNotice = false)
	{
		if (primary == null || !primary.HasSession)
		{
			return WidgetState.Hidden;
		}

		ChipState right = MediaChip(primary, ChipSlot.Right);
		if (lyricsMode)
		{
			ChipState left = new(
				primary.SessionKey,
				ChipSlot.Left,
				right.Playback,
				videoNotice ? ChipContentKind.VideoNotice : ChipContentKind.Lyrics);
			return new WidgetState(WidgetMode.LyricsPlay, RightChipBase.PlayPlay, left, right);
		}

		// Exactly three geometry families:
		// Single | PausedPlay (paused+play / paused+paused) | PlayPlay (play+play / lyrics above).
		if (side == null || !side.HasSession)
		{
			return new WidgetState(WidgetMode.Single, RightChipBase.Single, null, right);
		}

		ChipState leftMedia = MediaChip(side, ChipSlot.Left);
		bool playPlay = leftMedia.IsPlaying && right.IsPlaying;
		return new WidgetState(
			playPlay ? WidgetMode.PlayPlay : WidgetMode.PausedPlay,
			playPlay ? RightChipBase.PlayPlay : RightChipBase.PausedPlay,
			leftMedia,
			right);
	}

	public static WidgetState Plan(
		bool hasSession,
		string primaryKey,
		bool primaryPlaying,
		SideSessionViewModel? side,
		bool lyricsMode,
		bool videoNotice)
	{
		if (!hasSession || string.IsNullOrWhiteSpace(primaryKey))
		{
			return WidgetState.Hidden;
		}

		ChipState right = new(
			primaryKey,
			ChipSlot.Right,
			primaryPlaying ? ChipPlayback.Playing : ChipPlayback.Paused);
		if (lyricsMode)
		{
			ChipState left = new(
				primaryKey,
				ChipSlot.Left,
				right.Playback,
				videoNotice ? ChipContentKind.VideoNotice : ChipContentKind.Lyrics);
			return new WidgetState(WidgetMode.LyricsPlay, RightChipBase.PlayPlay, left, right);
		}

		if (side == null)
		{
			return new WidgetState(WidgetMode.Single, RightChipBase.Single, null, right);
		}

		ChipState leftMedia = new(
			side.SessionKey,
			ChipSlot.Left,
			side.IsPlaying ? ChipPlayback.Playing : ChipPlayback.Paused);
		bool playPlay = leftMedia.IsPlaying && right.IsPlaying;
		return new WidgetState(
			playPlay ? WidgetMode.PlayPlay : WidgetMode.PausedPlay,
			playPlay ? RightChipBase.PlayPlay : RightChipBase.PausedPlay,
			leftMedia,
			right);
	}

	private static ChipState MediaChip(MediaSessionSnapshot snapshot, ChipSlot slot) =>
		new(
			snapshot.SessionKey,
			slot,
			snapshot.IsPlaying ? ChipPlayback.Playing : ChipPlayback.Paused);
}
