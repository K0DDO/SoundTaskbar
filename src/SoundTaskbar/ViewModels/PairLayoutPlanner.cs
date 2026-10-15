using System;
using System.Collections.Generic;
using System.Linq;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

internal static class PairLayoutPlanner
{
	public static PairPlan Plan(IReadOnlyList<MediaSessionSnapshot> playing, string? stickyPrimaryKey, string? parkedSideKey = null, bool forceStickyPrimary = false)
	{
		if (playing.Count < 2)
		{
			return new PairPlan(PairKind.None, (playing.Count > 0) ? playing[0] : new MediaSessionSnapshot(), Array.Empty<MediaSessionSnapshot>(), 310.0);
		}
		List<MediaSessionSnapshot> list = playing.Where((MediaSessionSnapshot s) => s.IsVideo).ToList();
		MediaSessionSnapshot mediaSessionSnapshot = PickSticky(playing, stickyPrimaryKey);
		MediaSessionSnapshot primary;
		if (forceStickyPrimary && mediaSessionSnapshot != null)
		{
			primary = mediaSessionSnapshot;
		}
		else
		{
			primary = ((list.Count > 0) ? (PickSticky(list, stickyPrimaryKey) ?? list[0]) : (mediaSessionSnapshot ?? playing[0]));
		}
		MediaSessionSnapshot side;
		if (!string.IsNullOrEmpty(parkedSideKey))
		{
			side = playing.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == parkedSideKey) ?? playing.First((MediaSessionSnapshot s) => s.SessionKey != primary.SessionKey);
			if (side.SessionKey == primary.SessionKey)
			{
				primary = playing.First((MediaSessionSnapshot s) => s.SessionKey != side.SessionKey);
			}
		}
		else
		{
			side = playing.First((MediaSessionSnapshot s) => s.SessionKey != primary.SessionKey);
		}
		return new PairPlan(PairKind.PlayPlay, primary, new MediaSessionSnapshot[1] { side }, 310.0);
	}

	private static MediaSessionSnapshot? PickSticky(IReadOnlyList<MediaSessionSnapshot> candidates, string? stickyPrimaryKey)
	{
		if (string.IsNullOrEmpty(stickyPrimaryKey))
		{
			return null;
		}
		return candidates.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == stickyPrimaryKey);
	}
}
