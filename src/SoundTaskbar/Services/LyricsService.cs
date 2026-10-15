using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SoundTaskbar.Services;

public readonly record struct LyricLine(TimeSpan Start, string Text);

public sealed class LyricsResult
{
    public required IReadOnlyList<LyricLine> Lines { get; init; }
    public bool Instrumental { get; init; }
    public bool Found { get; init; }
}

/// <summary>
/// Synced lyrics from lrclib.net (LRC). No API key; identify via User-Agent.
/// </summary>
public sealed class LyricsService : IDisposable
{
    private static readonly Regex LrcLineRegex = new(
        @"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]\s*(.*)$",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private bool _disposed;

    public LyricsService()
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri("https://lrclib.net/"),
            Timeout = TimeSpan.FromSeconds(12)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "SoundTaskbar v0.2 (https://github.com/K0DDO/SoundTaskbar)");
    }

    public async Task<LyricsResult> FetchAsync(
        string title,
        string artist,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        title = CleanTitle(title);
        artist = artist?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
        {
            return new LyricsResult { Lines = Array.Empty<LyricLine>(), Found = false };
        }

        var durationSec = duration.TotalSeconds is > 1 and <= 3600
            ? (int)Math.Round(duration.TotalSeconds)
            : (int?)null;

        var artists = ExpandArtists(artist);
        foreach (var a in artists)
        {
            var exact = await TryGetAsync(title, a, durationSec, cancellationToken).ConfigureAwait(false);
            if (exact is not null)
            {
                return exact;
            }
        }

        foreach (var a in artists)
        {
            var searched = await TrySearchAsync(title, a, durationSec, cancellationToken).ConfigureAwait(false);
            if (searched is not null)
            {
                return searched;
            }
        }

        return new LyricsResult { Lines = Array.Empty<LyricLine>(), Found = false };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _http.Dispose();
    }

    private async Task<LyricsResult?> TryGetAsync(
        string title,
        string artist,
        int? durationSec,
        CancellationToken cancellationToken)
    {
        try
        {
            var url =
                $"api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            if (durationSec is int d)
            {
                url += $"&duration={d}";
            }

            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                await HonorRetryAfterAsync(response, cancellationToken).ConfigureAwait(false);
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var record = await response.Content.ReadFromJsonAsync<LrcLibRecord>(cancellationToken)
                .ConfigureAwait(false);
            return ToResult(record);
        }
        catch
        {
            return null;
        }
    }

    private async Task<LyricsResult?> TrySearchAsync(
        string title,
        string artist,
        int? durationSec,
        CancellationToken cancellationToken)
    {
        try
        {
            var url =
                $"api/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                await HonorRetryAfterAsync(response, cancellationToken).ConfigureAwait(false);
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var records = await response.Content
                .ReadFromJsonAsync<List<LrcLibRecord>>(cancellationToken)
                .ConfigureAwait(false);
            if (records is null || records.Count == 0)
            {
                return null;
            }

            LrcLibRecord? best = null;
            var bestScore = double.MinValue;
            foreach (var record in records)
            {
                if (record.Instrumental)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(record.SyncedLyrics) &&
                    string.IsNullOrWhiteSpace(record.PlainLyrics))
                {
                    continue;
                }

                var score = 0.0;
                if (!string.IsNullOrWhiteSpace(record.SyncedLyrics))
                {
                    score += 100;
                }

                if (durationSec is int want && record.Duration is > 0)
                {
                    var delta = Math.Abs(record.Duration.Value - want);
                    score += Math.Max(0, 40 - delta * 4);
                }

                if (string.Equals(record.TrackName, title, StringComparison.OrdinalIgnoreCase))
                {
                    score += 20;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = record;
                }
            }

            return best is null ? null : ToResult(best);
        }
        catch
        {
            return null;
        }
    }

    private static async Task HonorRetryAfterAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var seconds = 1;
        if (response.Headers.RetryAfter?.Delta is { } delta)
        {
            seconds = Math.Clamp((int)Math.Ceiling(delta.TotalSeconds), 1, 30);
        }

        await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
    }

    private static LyricsResult? ToResult(LrcLibRecord? record)
    {
        if (record is null)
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

        var lines = ParseLrc(record.SyncedLyrics);
        if (lines.Count > 0)
        {
            return new LyricsResult { Found = true, Lines = lines };
        }

        // Unsynced fallback: fake equal spacing so prev/current/next still works.
        var plain = (record.PlainLyrics ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (plain.Length == 0)
        {
            return null;
        }

        var cleaned = plain
            .Select(StripParentheticals)
            .Where(t => t.Length > 0)
            .ToList();
        if (cleaned.Count == 0)
        {
            return null;
        }

        var duration = record.Duration is > 1 ? record.Duration.Value : Math.Max(cleaned.Count * 4, 30);
        var step = duration / cleaned.Count;
        var fake = new List<LyricLine>(cleaned.Count);
        for (var i = 0; i < cleaned.Count; i++)
        {
            fake.Add(new LyricLine(TimeSpan.FromSeconds(i * step), cleaned[i]));
        }

        return new LyricsResult { Found = true, Lines = fake };
    }

    internal static IReadOnlyList<LyricLine> ParseLrc(string? synced)
    {
        if (string.IsNullOrWhiteSpace(synced))
        {
            return Array.Empty<LyricLine>();
        }

        var list = new List<LyricLine>();
        foreach (var raw in synced.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var matches = LrcLineRegex.Matches(line);
            if (matches.Count == 0)
            {
                continue;
            }

            var text = StripParentheticals(matches[^1].Groups[4].Value);
            if (text.Length == 0)
            {
                continue;
            }

            foreach (Match match in matches)
            {
                var min = int.Parse(match.Groups[1].Value);
                var sec = int.Parse(match.Groups[2].Value);
                var frac = match.Groups[3].Success ? match.Groups[3].Value : "0";
                if (frac.Length == 1)
                {
                    frac += "00";
                }
                else if (frac.Length == 2)
                {
                    frac += "0";
                }

                var ms = int.Parse(frac.Length > 3 ? frac[..3] : frac);
                var start = TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(sec) + TimeSpan.FromMilliseconds(ms);
                list.Add(new LyricLine(start, text));
            }
        }

        list.Sort((a, b) => a.Start.CompareTo(b.Start));
        return list;
    }

    private static string CleanTitle(string title)
    {
        var t = title.Trim();
        // Spotify often appends " - Remastered" / "(feat. …)" — keep feat, strip remaster noise lightly.
        foreach (var marker in new[] { " - Remastered", " - Remaster", " (Remastered", " [Remastered" })
        {
            var i = t.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i > 0)
            {
                t = t[..i].Trim();
            }
        }

        return t;
    }

    /// <summary>Drop (backup vocals) / [Chorus] style tags from lyric lines.</summary>
    internal static string StripParentheticals(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var cleaned = ParentheticalRegex.Replace(text, string.Empty);
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
        return cleaned;
    }

    private static readonly Regex ParentheticalRegex = new(
        @"\s*[\(\[][^\)\]]*[\)\]]",
        RegexOptions.Compiled);

    private static List<string> ExpandArtists(string artist)
    {
        var list = new List<string> { artist };
        foreach (var sep in new[] { ", ", " & ", " and ", " x ", " / ", ";" })
        {
            var parts = artist.Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 1)
            {
                list.Add(parts[0]);
                break;
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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
}
