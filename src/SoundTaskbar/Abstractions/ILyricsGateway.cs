using System;
using System.Threading;
using System.Threading.Tasks;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

public interface ILyricsGateway : IDisposable
{
	Task<LyricsResult> FetchAsync(
		string title,
		string artist,
		TimeSpan duration,
		CancellationToken cancellationToken = default);
}