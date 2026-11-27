using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SoundTaskbar.Services;

public sealed class LyricsService : Abstractions.ILyricsGateway
{
	private delegate void ConsiderCandidate(LyricsResult? candidate, string? gotTitle, string? gotArtist, double? gotDurationSec, int sourceRank, bool synced);

	private sealed class LrcmuxPayload
	{
		[JsonPropertyName("meta")]
		public LrcmuxMeta? Meta { get; set; }

		[JsonPropertyName("lines")]
		public List<LrcmuxLine>? Lines { get; set; }
	}

	private sealed class LrcmuxMeta
	{
		[JsonPropertyName("level")]
		public string? Level { get; set; }

		[JsonPropertyName("instrumental")]
		public bool Instrumental { get; set; }
	}

	private sealed class LrcmuxLine
	{
		[JsonPropertyName("text")]
		public string? Text { get; set; }

		[JsonPropertyName("start")]
		public int Start { get; set; }

		[JsonPropertyName("end")]
		public int End { get; set; }
	}

	private sealed class LrcLibRecord
	{
		[JsonPropertyName("trackName")]
		public string? TrackName { get; set; }

		[JsonPropertyName("artistName")]
		public string? ArtistName { get; set; }

		[JsonPropertyName("duration")]
		public double? Duration { get; set; }

		[JsonPropertyName("instrumental")]
		public bool Instrumental { get; set; }

		[JsonPropertyName("syncedLyrics")]
		public string? SyncedLyrics { get; set; }

		[JsonPropertyName("plainLyrics")]
		public string? PlainLyrics { get; set; }
	}

	private static readonly Regex LrcLineRegex = new Regex("\\[(\\d{1,2}):(\\d{2})(?:\\.(\\d{1,3}))?\\](.*)$", RegexOptions.Compiled);

	private static readonly Regex LrcOffsetRegex = new Regex("\\[offset:\\s*([+-]?\\d+)\\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private static readonly Regex MatchParenRegex = new Regex("[\\(\\[][^\\)\\]]*[\\)\\]]", RegexOptions.Compiled);

	private readonly HttpClient _http;

	private bool _disposed;

	public LyricsService()
	{
		_http = new HttpClient
		{
			Timeout = TimeSpan.FromSeconds(14.0)
		};
		_http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "SoundTaskbar v0.2 (https://github.com/K0DDO/SoundTaskbar)");
	}

	public async Task<LyricsResult> FetchAsync(string title, string artist, TimeSpan duration, CancellationToken cancellationToken = default(CancellationToken))
	{
		title = CleanTitle(title);
		artist = artist?.Trim() ?? string.Empty;
		if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
		{
			return new LyricsResult
			{
				Lines = Array.Empty<LyricLine>(),
				Found = false
			};
		}
		double totalSeconds = duration.TotalSeconds;
		int? durationSec = ((totalSeconds > 1.0 && totalSeconds <= 3600.0) ? new int?((int)Math.Round(duration.TotalSeconds)) : ((int?)null));
		TimeSpan timeSpan;
		if (durationSec.HasValue)
		{
			int ds = durationSec.GetValueOrDefault();
			timeSpan = TimeSpan.FromSeconds(ds);
		}
		else
		{
			timeSpan = TimeSpan.Zero;
		}
		TimeSpan trackDur = timeSpan;
		List<string> artists = ExpandArtists(artist);
		LyricsResult best = null;
		double bestScore = double.MinValue;
		foreach (string a in artists)
		{
			var (result, record) = await TryLrcLibGetAsync(title, a, durationSec, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (record != null)
			{
				Consider(result, record.TrackName ?? title, record.ArtistName ?? a, record.Duration, 100, !string.IsNullOrWhiteSpace(record.SyncedLyrics));
			}
		}
		using (List<string>.Enumerator enumerator2 = artists.GetEnumerator())
		{
			while (enumerator2.MoveNext())
			{
				await ConsiderLrcLibSearchAsync(artist: enumerator2.Current, title: title, durationSec: durationSec, trackDur: trackDur, cancellationToken: cancellationToken, freeQuery: null, sourceRank: 75, consider: Consider).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		foreach (string a2 in artists)
		{
			await ConsiderLrcLibSearchAsync(title, a2, durationSec, trackDur, cancellationToken, a2 + " " + title, 55, Consider).ConfigureAwait(continueOnCapturedContext: false);
		}
		foreach (string a3 in artists)
		{
			LyricsResult candidate = await TryLrcmuxAsync(title, a3, durationSec, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			string gotTitle = title;
			double? gotDurationSec;
			if (durationSec.HasValue)
			{
				int d = durationSec.GetValueOrDefault();
				gotDurationSec = d;
			}
			else
			{
				gotDurationSec = null;
			}
			Consider(candidate, gotTitle, a3, gotDurationSec, 25, synced: true);
		}
		if (best != null && durationSec.HasValue && !best.Instrumental && bestScore < 40.0)
		{
			return new LyricsResult
			{
				Lines = Array.Empty<LyricLine>(),
				Found = false
			};
		}
		return best ?? new LyricsResult
		{
			Lines = Array.Empty<LyricLine>(),
			Found = false
		};
		void Consider(LyricsResult? lyricsResult, string? text, string? gotArtist, double? gotDurationSec2, int sourceRank, bool synced)
		{
			if (lyricsResult != null && lyricsResult.Found && (lyricsResult.Instrumental || string.IsNullOrWhiteSpace(text) || TitlesCompatible(title, text)) && (lyricsResult.Instrumental || string.IsNullOrWhiteSpace(gotArtist) || ArtistsCompatible(artist, gotArtist)))
			{
				double num = ScoreCandidate(lyricsResult, trackDur, durationSec, gotDurationSec2, title, text, artist, gotArtist, sourceRank, synced);
				if ((!durationSec.HasValue || lyricsResult.Instrumental || !(num < 55.0) || !(bestScore >= 55.0)) && num > bestScore)
				{
					bestScore = num;
					best = lyricsResult;
				}
			}
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_http.Dispose();
		}
	}

	private async Task<LyricsResult?> TryLrcmuxAsync(string title, string artist, int? durationSec, CancellationToken cancellationToken)
	{
		try
		{
			string url = $"https://api.lrcmux.dev/get?artist={Uri.EscapeDataString(artist)}&title={Uri.EscapeDataString(title)}&format=json";
			int d = default;
			int num;
			if (durationSec.HasValue)
			{
				d = durationSec.GetValueOrDefault();
				num = 1;
			}
			else
			{
				num = 0;
			}
			if (num != 0)
			{
				url += $"&duration={d}";
			}
			using HttpResponseMessage response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (response.StatusCode == HttpStatusCode.NotFound)
			{
				return null;
			}
			if (response.StatusCode == HttpStatusCode.TooManyRequests)
			{
				await HonorRetryAfterAsync(response, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
				return null;
			}
			if (!response.IsSuccessStatusCode)
			{
				return null;
			}
			LrcmuxPayload payload = await response.Content.ReadFromJsonAsync<LrcmuxPayload>(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (payload == null)
			{
				return null;
			}
			if (payload.Meta?.Instrumental ?? false)
			{
				return new LyricsResult
				{
					Found = true,
					Instrumental = true,
					Lines = Array.Empty<LyricLine>()
				};
			}
			string level = payload.Meta?.Level ?? "none";
			string text = level;
			if ((!(text == "word") && !(text == "line")) || 1 == 0)
			{
				return null;
			}
			if (payload.Lines == null || payload.Lines.Count == 0)
			{
				return null;
			}
			List<LyricLine> lines = new List<LyricLine>(payload.Lines.Count);
			foreach (LrcmuxLine line in payload.Lines)
			{
				string text2 = NormalizeLyricText(line.Text);
				int startMs = Math.Max(0, line.Start);
				lines.Add(new LyricLine(TimeSpan.FromMilliseconds(startMs), text2));
			}
			if (lines.Count == 0 || lines.All((LyricLine l) => string.IsNullOrEmpty(l.Text)))
			{
				return null;
			}
			lines.Sort((LyricLine a, LyricLine b) => a.Start.CompareTo(b.Start));
			TimeSpan timeSpan;
			if (durationSec.HasValue)
			{
				int ds = durationSec.GetValueOrDefault();
				timeSpan = TimeSpan.FromSeconds(ds);
			}
			else
			{
				timeSpan = TimeSpan.Zero;
			}
			TimeSpan trackDur = timeSpan;
			return AcceptAligned(lines, trackDur, null);
		}
		catch
		{
			return null;
		}
	}

	private async Task<(LyricsResult? Result, LrcLibRecord? Record)> TryLrcLibGetAsync(string title, string artist, int? durationSec, CancellationToken cancellationToken)
	{
		try
		{
			string url = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist);
			int d = default;
			int num;
			if (durationSec.HasValue)
			{
				d = durationSec.GetValueOrDefault();
				num = 1;
			}
			else
			{
				num = 0;
			}
			if (num != 0)
			{
				url += $"&duration={d}";
			}
			using HttpResponseMessage response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (response.StatusCode == HttpStatusCode.NotFound)
			{
				return (Result: null, Record: null);
			}
			if (response.StatusCode == HttpStatusCode.TooManyRequests)
			{
				await HonorRetryAfterAsync(response, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
				return (Result: null, Record: null);
			}
			if (!response.IsSuccessStatusCode)
			{
				return (Result: null, Record: null);
			}
			LrcLibRecord record = await response.Content.ReadFromJsonAsync<LrcLibRecord>(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			TimeSpan timeSpan;
			if (durationSec.HasValue)
			{
				int ds = durationSec.GetValueOrDefault();
				timeSpan = TimeSpan.FromSeconds(ds);
			}
			else
			{
				timeSpan = TimeSpan.Zero;
			}
			TimeSpan trackDur = timeSpan;
			return (Result: ToLrcLibResult(record, trackDur), Record: record);
		}
		catch
		{
			return (Result: null, Record: null);
		}
	}

	private async Task ConsiderLrcLibSearchAsync(string title, string artist, int? durationSec, TimeSpan trackDur, CancellationToken cancellationToken, string? freeQuery, int sourceRank, ConsiderCandidate consider)
	{
		try
		{
			string url = (string.IsNullOrWhiteSpace(freeQuery) ? ("https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(artist)) : ("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(freeQuery)));
			using HttpResponseMessage response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (response.StatusCode == HttpStatusCode.TooManyRequests)
			{
				await HonorRetryAfterAsync(response, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			if (!response.IsSuccessStatusCode)
			{
				return;
			}
			List<LrcLibRecord> records = await response.Content.ReadFromJsonAsync<List<LrcLibRecord>>(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			if (records == null || records.Count == 0)
			{
				return;
			}
			foreach (LrcLibRecord record in records)
			{
				if (!record.Instrumental && (!string.IsNullOrWhiteSpace(record.SyncedLyrics) || !string.IsNullOrWhiteSpace(record.PlainLyrics)) && TitlesCompatible(title, record.TrackName ?? string.Empty) && ArtistsCompatible(artist, record.ArtistName ?? string.Empty))
				{
					LyricsResult candidate = ToLrcLibResult(record, trackDur);
					if (candidate != null)
					{
						consider(candidate, record.TrackName, record.ArtistName, record.Duration, sourceRank, !string.IsNullOrWhiteSpace(record.SyncedLyrics));
					}
				}
			}
		}
		catch
		{
		}
	}

	private static double ScoreCandidate(LyricsResult candidate, TimeSpan trackDur, int? wantDurationSec, double? gotDurationSec, string wantTitle, string? gotTitle, string wantArtist, string? gotArtist, int sourceRank, bool synced)
	{
		if (candidate.Instrumental)
		{
			return 40.0 + (double)sourceRank * 0.05;
		}
		if (candidate.Lines.Count == 0)
		{
			return double.MinValue;
		}
		double num = (double)sourceRank * 0.15;
		num += ScoreTiming(candidate.Lines, trackDur);
		num = ((!synced) ? (num - 35.0) : (num + 28.0));
		if (wantDurationSec.HasValue)
		{
			int valueOrDefault = wantDurationSec.GetValueOrDefault();
			if (gotDurationSec.HasValue && gotDurationSec.GetValueOrDefault() > 0.0)
			{
				double num2 = Math.Abs(gotDurationSec.Value - (double)valueOrDefault);
				if (num2 <= 2.0)
				{
					num += 40.0;
				}
				else if (num2 <= 5.0)
				{
					num += 28.0;
				}
				else if (num2 <= 12.0)
				{
					num += 12.0;
				}
				else
				{
					num = ((!(num2 <= 18.0)) ? (num - 55.0) : (num - 15.0));
				}
				goto IL_01ab;
			}
		}
		if (!wantDurationSec.HasValue)
		{
			num -= 8.0;
		}
		goto IL_01ab;
		IL_01ab:
		string text = NormalizeMatchKey(wantTitle);
		string text2 = NormalizeMatchKey(gotTitle ?? string.Empty);
		if (text.Length > 0 && text2.Length > 0)
		{
			if (string.Equals(text, text2, StringComparison.Ordinal))
			{
				num += 35.0;
			}
			else if (TitlesCompatible(wantTitle, gotTitle ?? string.Empty))
			{
				num += 22.0;
			}
		}
		if (ArtistsCompatible(wantArtist, gotArtist ?? string.Empty))
		{
			string a = NormalizeMatchKey(wantArtist);
			string b = NormalizeMatchKey(gotArtist ?? string.Empty);
			num += (double)(string.Equals(a, b, StringComparison.Ordinal) ? 20 : 10);
		}
		return num;
	}

	private static string NormalizeMatchKey(string value)
	{
		string input = value.Trim().ToLowerInvariant();
		input = MatchParenRegex.Replace(input, " ");
		return Regex.Replace(input, "\\s+", " ").Trim();
	}

	private static bool TitlesCompatible(string want, string got)
	{
		string text = NormalizeMatchKey(want);
		string text2 = NormalizeMatchKey(got);
		if (text.Length < 2 || text2.Length < 2)
		{
			return false;
		}
		if (string.Equals(text, text2, StringComparison.Ordinal))
		{
			return true;
		}
		string text3;
		string text4;
		if (text.Length <= text2.Length)
		{
			text3 = text;
			text4 = text2;
		}
		else
		{
			text3 = text2;
			text4 = text;
		}
		return text4.Contains(text3, StringComparison.Ordinal) && (double)text3.Length >= (double)text4.Length * 0.72;
	}

	private static bool ArtistsCompatible(string want, string got)
	{
		string text = NormalizeMatchKey(want);
		string text2 = NormalizeMatchKey(got);
		if (text.Length < 1 || text2.Length < 1)
		{
			return false;
		}
		if (string.Equals(text, text2, StringComparison.Ordinal))
		{
			return true;
		}
		return text.Contains(text2, StringComparison.Ordinal) || text2.Contains(text, StringComparison.Ordinal);
	}

	private static async Task HonorRetryAfterAsync(HttpResponseMessage response, CancellationToken ct)
	{
		int seconds = 1;
		TimeSpan? timeSpan = response.Headers.RetryAfter?.Delta;
		TimeSpan delta = default;
		int num;
		if (timeSpan.HasValue)
		{
			delta = timeSpan.GetValueOrDefault();
			num = 1;
		}
		else
		{
			num = 0;
		}
		if (num != 0)
		{
			seconds = Math.Clamp((int)Math.Ceiling(delta.TotalSeconds), 1, 30);
		}
		await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private static LyricsResult? ToLrcLibResult(LrcLibRecord? record, TimeSpan trackDuration)
	{
		if (record == null)
		{
			return null;
		}
		if (record.Instrumental)
		{
			return new LyricsResult
			{
				Found = true,
				Instrumental = true,
				Lines = Array.Empty<LyricLine>()
			};
		}
		double? duration = record.Duration;
		TimeSpan? sourceDuration = ((duration.HasValue && duration.GetValueOrDefault() > 1.0) ? new TimeSpan?(TimeSpan.FromSeconds(record.Duration.Value)) : ((TimeSpan?)null));
		var (readOnlyList, offsetTag) = ParseLrcDetailed(record.SyncedLyrics);
		if (readOnlyList.Count > 0)
		{
			return AcceptAligned(readOnlyList, trackDuration, sourceDuration, offsetTag);
		}
		string[] array = (record.PlainLyrics ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (array.Length == 0)
		{
			return null;
		}
		List<string> list = (from t in array.Select(NormalizeLyricText)
			where t.Length > 0
			select t).ToList();
		if (list.Count == 0)
		{
			return null;
		}
		double num;
		if (!(trackDuration.TotalSeconds > 1.0))
		{
			duration = record.Duration;
			num = ((duration.HasValue && duration.GetValueOrDefault() > 1.0) ? record.Duration.Value : ((double)Math.Max(list.Count * 4, 30)));
		}
		else
		{
			num = trackDuration.TotalSeconds;
		}
		double num2 = num;
		double num3 = Math.Max(num2 - 6.0, (double)list.Count * 2.0);
		double num4 = num3 / (double)list.Count;
		List<LyricLine> list2 = new List<LyricLine>(list.Count);
		for (int num5 = 0; num5 < list.Count; num5++)
		{
			list2.Add(new LyricLine(TimeSpan.FromSeconds(3.0 + (double)num5 * num4), list[num5]));
		}
		return new LyricsResult
		{
			Found = true,
			Lines = list2
		};
	}

	private static LyricsResult? AcceptAligned(IReadOnlyList<LyricLine> lines, TimeSpan trackDuration, TimeSpan? sourceDuration, TimeSpan offsetTag = default(TimeSpan))
	{
		IReadOnlyList<LyricLine> readOnlyList = AlignToDuration(lines, trackDuration, sourceDuration, offsetTag);
		if (readOnlyList.Count == 0)
		{
			return null;
		}
		if (trackDuration > TimeSpan.FromSeconds(45.0) && ScoreTiming(readOnlyList, trackDuration) < 20.0)
		{
			return null;
		}
		return new LyricsResult
		{
			Found = true,
			Lines = readOnlyList
		};
	}

	internal static IReadOnlyList<LyricLine> AlignToDuration(IReadOnlyList<LyricLine> lines, TimeSpan trackDuration, TimeSpan? sourceDuration, TimeSpan offsetTag = default(TimeSpan))
	{
		if (lines.Count == 0)
		{
			return lines;
		}
		List<LyricLine> list = new List<LyricLine>(lines.Count);
		foreach (LyricLine line in lines)
		{
			TimeSpan timeSpan = line.Start + offsetTag;
			if (timeSpan < TimeSpan.Zero)
			{
				timeSpan = TimeSpan.Zero;
			}
			list.Add(new LyricLine(timeSpan, line.Text));
		}
		list.Sort((LyricLine a, LyricLine b) => a.Start.CompareTo(b.Start));
		if (trackDuration > TimeSpan.FromSeconds(20.0) && sourceDuration.HasValue)
		{
			TimeSpan valueOrDefault = sourceDuration.GetValueOrDefault();
			if (valueOrDefault.TotalSeconds > 20.0 && Math.Abs(trackDuration.TotalSeconds - valueOrDefault.TotalSeconds) >= 0.5)
			{
				double num = trackDuration.TotalSeconds / valueOrDefault.TotalSeconds;
				if (num >= 0.92 && num <= 1.08)
				{
					for (int num2 = 0; num2 < list.Count; num2++)
					{
						TimeSpan start = TimeSpan.FromSeconds(list[num2].Start.TotalSeconds * num);
						list[num2] = new LyricLine(start, list[num2].Text);
					}
				}
				else if (Math.Abs(trackDuration.TotalSeconds - valueOrDefault.TotalSeconds) <= 12.0)
				{
					TimeSpan timeSpan2 = TimeSpan.FromSeconds((trackDuration.TotalSeconds - valueOrDefault.TotalSeconds) * 0.35);
					for (int num3 = 0; num3 < list.Count; num3++)
					{
						TimeSpan timeSpan3 = list[num3].Start + timeSpan2;
						if (timeSpan3 < TimeSpan.Zero)
						{
							timeSpan3 = TimeSpan.Zero;
						}
						list[num3] = new LyricLine(timeSpan3, list[num3].Text);
					}
				}
			}
		}
		if (trackDuration > TimeSpan.FromSeconds(30.0))
		{
			TimeSpan start2 = list[list.Count - 1].Start;
			TimeSpan timeSpan4 = start2 - trackDuration;
			if (timeSpan4 > TimeSpan.FromSeconds(6.0))
			{
				TimeSpan timeSpan5 = timeSpan4 + TimeSpan.FromSeconds(1.5);
				for (int num4 = 0; num4 < list.Count; num4++)
				{
					TimeSpan timeSpan6 = list[num4].Start - timeSpan5;
					if (timeSpan6 < TimeSpan.Zero)
					{
						timeSpan6 = TimeSpan.Zero;
					}
					list[num4] = new LyricLine(timeSpan6, list[num4].Text);
				}
			}
		}
		return list;
	}

	internal static double ScoreTiming(IReadOnlyList<LyricLine> lines, TimeSpan trackDuration)
	{
		if (lines.Count == 0)
		{
			return 0.0;
		}
		if (trackDuration <= TimeSpan.FromSeconds(1.0))
		{
			return 55.0;
		}
		List<LyricLine> list = lines.Where((LyricLine l) => !string.IsNullOrWhiteSpace(l.Text)).ToList();
		if (list.Count == 0)
		{
			return 10.0;
		}
		TimeSpan start = list[0].Start;
		TimeSpan start2 = list[list.Count - 1].Start;
		double totalSeconds = trackDuration.TotalSeconds;
		double totalSeconds2 = start2.TotalSeconds;
		double totalSeconds3 = start.TotalSeconds;
		double num = totalSeconds2 / totalSeconds;
		double num2 = 30.0;
		if (num >= 0.84 && num <= 0.98)
		{
			num2 += 45.0;
		}
		else if ((num >= 0.78 && (num < 0.84 || (num > 0.98 && num <= 1.04))) ? true : false)
		{
			num2 += 28.0;
		}
		else if (num >= 0.55 && num < 0.78)
		{
			num2 += 8.0;
			num2 -= (0.78 - num) * 40.0;
		}
		else if (num > 1.12)
		{
			num2 -= 35.0;
		}
		else if (num < 0.45 && totalSeconds > 90.0)
		{
			num2 -= 35.0;
		}
		if (totalSeconds3 >= 1.5 && totalSeconds3 <= totalSeconds * 0.2)
		{
			num2 += 12.0;
		}
		else if (totalSeconds3 < 0.05 && list.Count > 20)
		{
			num2 -= 6.0;
		}
		else if (totalSeconds3 > totalSeconds * 0.45 && totalSeconds > 60.0)
		{
			num2 -= 25.0;
		}
		double num3 = Math.Max(totalSeconds2 - totalSeconds3, 1.0);
		double num4 = (double)list.Count / num3;
		if (num4 >= 0.25 && num4 <= 0.9)
		{
			num2 += 10.0;
		}
		int num5 = 0;
		for (int num6 = 1; num6 < list.Count; num6++)
		{
			if ((list[num6].Start - list[num6 - 1].Start).TotalSeconds > 90.0)
			{
				num5++;
			}
		}
		num2 -= (double)(num5 * 12);
		if (list.Count >= 12)
		{
			num2 += 6.0;
		}
		return num2;
	}

	internal static IReadOnlyList<LyricLine> ParseLrc(string? synced)
	{
		return ParseLrcDetailed(synced).Lines;
	}

	internal static (IReadOnlyList<LyricLine> Lines, TimeSpan OffsetTag) ParseLrcDetailed(string? synced)
	{
		if (string.IsNullOrWhiteSpace(synced))
		{
			return (Lines: Array.Empty<LyricLine>(), OffsetTag: TimeSpan.Zero);
		}
		TimeSpan item = TimeSpan.Zero;
		List<LyricLine> list = new List<LyricLine>();
		string[] array = synced.Split('\n');
		foreach (string text in array)
		{
			string text2 = text.Trim();
			if (text2.Length == 0)
			{
				continue;
			}
			Match match = LrcOffsetRegex.Match(text2);
			if (match.Success && int.TryParse(match.Groups[1].Value, out var result))
			{
				item = TimeSpan.FromMilliseconds(result);
				continue;
			}
			MatchCollection matchCollection = LrcLineRegex.Matches(text2);
			if (matchCollection.Count == 0)
			{
				continue;
			}
			string text3 = NormalizeLyricText(matchCollection[matchCollection.Count - 1].Groups[4].Value);
			foreach (Match item2 in matchCollection)
			{
				int num = int.Parse(item2.Groups[1].Value);
				int num2 = int.Parse(item2.Groups[2].Value);
				string text4 = (item2.Groups[3].Success ? item2.Groups[3].Value : "0");
				if (text4.Length == 1)
				{
					text4 += "00";
				}
				else if (text4.Length == 2)
				{
					text4 += "0";
				}
				int num3 = int.Parse((text4.Length > 3) ? text4.Substring(0, 3) : text4);
				TimeSpan start = TimeSpan.FromMinutes(num) + TimeSpan.FromSeconds(num2) + TimeSpan.FromMilliseconds(num3);
				list.Add(new LyricLine(start, text3));
			}
		}
		list.Sort((LyricLine a, LyricLine b) => a.Start.CompareTo(b.Start));
		return (Lines: list, OffsetTag: item);
	}

	private static string CleanTitle(string title)
	{
		string text = title.Trim();
		string[] array = new string[4] { " - Remastered", " - Remaster", " (Remastered", " [Remastered" };
		foreach (string value in array)
		{
			int num = text.IndexOf(value, StringComparison.OrdinalIgnoreCase);
			if (num > 0)
			{
				text = text.Substring(0, num).Trim();
			}
		}
		return text;
	}

	internal static string NormalizeLyricText(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return string.Empty;
		}
		return Regex.Replace(text.Trim(), "\\s{2,}", " ");
	}

	private static List<string> ExpandArtists(string artist)
	{
		List<string> list = new List<string> { artist };
		string[] array = new string[6] { ", ", " & ", " and ", " x ", " / ", ";" };
		foreach (string separator in array)
		{
			string[] array2 = artist.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (array2.Length > 1)
			{
				list.Add(array2[0]);
				break;
			}
		}
		return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}
}
