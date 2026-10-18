using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SoundTaskbar.Services;

/// <summary>
/// Local Discord IPC (StreamKit-style) for self mute/deafen and speaking events.
/// </summary>
public sealed class DiscordRpcService : IDisposable
{
	public const string StreamKitClientId = "207646673902501888";
	private const string TokenExchangeUrl = "https://streamkit.discord.com/overlay/token";
	private const int OpHandshake = 0;
	private const int OpFrame = 1;
	private const int OpClose = 2;
	private const int OpPing = 3;
	private const int OpPong = 4;
	private static readonly TimeSpan AuthorizeTimeout = TimeSpan.FromMinutes(3);
	private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(12);
	private static readonly TimeSpan AuthorizeRetryCooldown = TimeSpan.FromMinutes(2);

	private readonly object _gate = new();
	private readonly HttpClient _http = new()
	{
		Timeout = TimeSpan.FromSeconds(12),
		DefaultRequestHeaders = { { "User-Agent", "SoundTaskbar/1.0" } }
	};
	private NamedPipeClientStream? _pipe;
	private CancellationTokenSource? _loopCts;
	private CancellationTokenSource? _sessionCts;
	private Task? _loopTask;
	private readonly Dictionary<string, TaskCompletionSource<JsonNode?>> _pending = new(StringComparer.Ordinal);
	private bool _disposed;
	private bool _authenticated;
	private string? _userId;
	private string? _voiceChannelId;
	private string? _accessToken;
	private long _authorizeBlockedUntilTicks;
	private bool _authorizeInFlight;

	public bool IsConnected
	{
		get
		{
			lock (_gate)
			{
				return _pipe is { IsConnected: true } && _authenticated;
			}
		}
	}

	public bool IsMuted { get; private set; }
	public bool IsDeafened { get; private set; }
	public bool IsSpeaking { get; private set; }
	public float OutputVolume { get; private set; } = 100f;

	public event EventHandler? StateChanged;

	public async Task StartAsync()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		_accessToken = LoadToken();
		_loopCts = new CancellationTokenSource();
		_loopTask = Task.Run(() => RunLoopAsync(_loopCts.Token));
		await Task.CompletedTask;
	}

	public Task ToggleMuteAsync() => SetVoiceAsync(mute: !IsMuted, deaf: null);

	public Task ToggleDeafenAsync()
	{
		// Discord deafen also mutes the mic; undeafen clears both.
		bool deafen = !IsDeafened;
		return SetVoiceAsync(mute: deafen, deaf: deafen);
	}

	public Task SetOutputVolumeAsync(float volume)
	{
		volume = Math.Clamp(volume, 0f, 200f);
		return SendCommandAsync("SET_VOICE_SETTINGS", new JsonObject
		{
			["output"] = new JsonObject { ["volume"] = volume }
		});
	}

	private async Task SetVoiceAsync(bool? mute, bool? deaf)
	{
		JsonObject args = new();
		if (mute.HasValue)
		{
			args["mute"] = mute.Value;
		}
		if (deaf.HasValue)
		{
			args["deaf"] = deaf.Value;
		}
		await SendCommandAsync("SET_VOICE_SETTINGS", args);
		await TryRefreshVoiceSettingsAsync();
	}

	private async Task RunLoopAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested && !_disposed)
		{
			CancellationTokenSource? sessionCts = null;
			try
			{
				await ConnectPipeAsync(ct);
				sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
				lock (_gate)
				{
					_sessionCts?.Cancel();
					_sessionCts?.Dispose();
					_sessionCts = sessionCts;
				}

				// Pump must run during auth — otherwise AUTHORIZE/AUTHENTICATE replies are never read.
				Task pumpTask = Task.Run(() => PumpAsync(sessionCts.Token), sessionCts.Token);
				await EnsureAuthenticatedAsync(sessionCts.Token);
				_ = Task.Run(() => PollLoopAsync(sessionCts.Token), sessionCts.Token);
				RaiseState();
				await pumpTask;
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				break;
			}
			catch
			{
			}
			finally
			{
				try
				{
					sessionCts?.Cancel();
				}
				catch
				{
				}
				ClearConnection();
				RaiseState();
			}

			try
			{
				await Task.Delay(2500, ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
		}
	}

	private async Task ConnectPipeAsync(CancellationToken ct)
	{
		ClearConnection();
		NamedPipeClientStream? pipe = null;
		for (int i = 0; i < 10; i++)
		{
			try
			{
				pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
				await pipe.ConnectAsync(400, ct);
				break;
			}
			catch
			{
				pipe?.Dispose();
				pipe = null;
			}
		}
		if (pipe == null)
		{
			throw new IOException("Discord IPC not found");
		}

		lock (_gate)
		{
			_pipe = pipe;
		}

		await WriteFrameAsync(OpHandshake, new JsonObject
		{
			["v"] = 1,
			["client_id"] = StreamKitClientId
		}, ct);

		JsonNode? ready = await ReadFrameAsync(ct);
		if (ready?["evt"]?.GetValue<string>() != "READY")
		{
			throw new InvalidOperationException("Discord READY missing");
		}
	}

	private async Task EnsureAuthenticatedAsync(CancellationToken ct)
	{
		if (!string.IsNullOrWhiteSpace(_accessToken))
		{
			try
			{
				await AuthenticateAsync(_accessToken, ct);
				await PostAuthSetupAsync(ct);
				return;
			}
			catch
			{
				// Invalid token is cleared inside AuthenticateAsync. If it remains,
				// this was a transient IPC failure — reconnect later, do not re-prompt.
				if (!string.IsNullOrWhiteSpace(_accessToken))
				{
					throw;
				}
			}
		}

		if (Environment.TickCount64 < _authorizeBlockedUntilTicks || _authorizeInFlight)
		{
			throw new InvalidOperationException("Discord AUTHORIZE cooling down");
		}

		_authorizeInFlight = true;
		try
		{
			string? code = await AuthorizeAsync(ct);
			if (string.IsNullOrWhiteSpace(code))
			{
				_authorizeBlockedUntilTicks = Environment.TickCount64 + (long)AuthorizeRetryCooldown.TotalMilliseconds;
				throw new InvalidOperationException("Discord AUTHORIZE failed");
			}

			string? token = await ExchangeTokenAsync(code, ct);
			if (string.IsNullOrWhiteSpace(token))
			{
				_authorizeBlockedUntilTicks = Environment.TickCount64 + (long)AuthorizeRetryCooldown.TotalMilliseconds;
				throw new InvalidOperationException("Discord token exchange failed");
			}

			_accessToken = token;
			SaveToken(token);
			await AuthenticateAsync(token, ct);
			await PostAuthSetupAsync(ct);
			_authorizeBlockedUntilTicks = 0;
		}
		finally
		{
			_authorizeInFlight = false;
		}
	}

	private async Task PostAuthSetupAsync(CancellationToken ct)
	{
		await TryRefreshVoiceSettingsAsync();
		try
		{
			await SubscribeVoiceChannelAsync(ct);
		}
		catch
		{
			// Voice channel subscribe is optional until the user joins VC.
		}
	}

	private async Task PollLoopAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested && IsConnected)
		{
			try
			{
				await TryRefreshVoiceSettingsAsync();
				await SubscribeVoiceChannelAsync(ct);
			}
			catch
			{
			}
			try
			{
				await Task.Delay(4000, ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
		}
	}

	private async Task AuthenticateAsync(string token, CancellationToken ct)
	{
		JsonNode? data = await SendCommandAsync("AUTHENTICATE", new JsonObject { ["access_token"] = token }, ct, CommandTimeout);
		_userId = data?["user"]?["id"]?.GetValue<string>();
		_authenticated = !string.IsNullOrWhiteSpace(_userId);
		if (!_authenticated)
		{
			_accessToken = null;
			SaveToken(null);
			throw new InvalidOperationException("AUTHENTICATE rejected");
		}
	}

	private async Task<string?> AuthorizeAsync(CancellationToken ct)
	{
		JsonNode? data = await SendCommandAsync("AUTHORIZE", new JsonObject
		{
			["client_id"] = StreamKitClientId,
			["scopes"] = new JsonArray("rpc", "rpc.voice.read", "rpc.voice.write"),
			["prompt"] = "none"
		}, ct, AuthorizeTimeout);
		return data?["code"]?.GetValue<string>();
	}

	private async Task<string?> ExchangeTokenAsync(string code, CancellationToken ct)
	{
		for (int attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				using HttpRequestMessage request = new(HttpMethod.Post, TokenExchangeUrl);
				request.Content = new StringContent(
					new JsonObject { ["code"] = code }.ToJsonString(),
					Encoding.UTF8,
					"application/json");
				using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
				string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
				if (!response.IsSuccessStatusCode)
				{
					await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
					continue;
				}
				JsonNode? node = JsonNode.Parse(body);
				string? token = node?["access_token"]?.GetValue<string>();
				if (!string.IsNullOrWhiteSpace(token))
				{
					return token;
				}
			}
			catch
			{
				await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
			}
		}
		return null;
	}

	private async Task TryRefreshVoiceSettingsAsync()
	{
		try
		{
			JsonNode? data = await SendCommandAsync("GET_VOICE_SETTINGS", new JsonObject());
			if (data == null)
			{
				return;
			}
			IsMuted = data["mute"]?.GetValue<bool>() ?? false;
			IsDeafened = data["deaf"]?.GetValue<bool>() ?? false;
			OutputVolume = data["output"]?["volume"]?.GetValue<float>() ?? OutputVolume;
			RaiseState();
		}
		catch
		{
		}
	}

	private async Task SubscribeVoiceChannelAsync(CancellationToken ct)
	{
		JsonNode? channel = await SendCommandAsync("GET_SELECTED_VOICE_CHANNEL", new JsonObject(), ct, CommandTimeout);
		string? id = channel?["id"]?.GetValue<string>();
		if (string.IsNullOrWhiteSpace(id))
		{
			if (_voiceChannelId != null)
			{
				_voiceChannelId = null;
				IsSpeaking = false;
				RaiseState();
			}
			return;
		}
		if (string.Equals(id, _voiceChannelId, StringComparison.Ordinal))
		{
			return;
		}
		_voiceChannelId = id;
		await SendCommandAsync("SUBSCRIBE", new JsonObject { ["channel_id"] = id }, ct, CommandTimeout, evt: "SPEAKING_START");
		await SendCommandAsync("SUBSCRIBE", new JsonObject { ["channel_id"] = id }, ct, CommandTimeout, evt: "SPEAKING_STOP");
		await SendCommandAsync("SUBSCRIBE", new JsonObject(), ct, CommandTimeout, evt: "VOICE_SETTINGS_UPDATE");
	}

	private async Task PumpAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			JsonNode? frame = await ReadFrameAsync(ct);
			if (frame == null)
			{
				throw new IOException("Discord IPC closed");
			}
			HandleFrame(frame);
		}
	}

	private void HandleFrame(JsonNode frame)
	{
		string? evt = frame["evt"]?.GetValue<string>();
		string? nonce = frame["nonce"]?.GetValue<string>();
		JsonNode? data = frame["data"];

		if (!string.IsNullOrWhiteSpace(nonce))
		{
			TaskCompletionSource<JsonNode?>? tcs;
			lock (_gate)
			{
				_pending.Remove(nonce, out tcs);
			}
			if (string.Equals(evt, "ERROR", StringComparison.OrdinalIgnoreCase))
			{
				string message = data?["message"]?.ToString() ?? "Discord RPC error";
				tcs?.TrySetException(new InvalidOperationException(message));
			}
			else
			{
				tcs?.TrySetResult(data);
			}
		}

		if (string.Equals(evt, "VOICE_SETTINGS_UPDATE", StringComparison.OrdinalIgnoreCase) && data != null)
		{
			IsMuted = data["mute"]?.GetValue<bool>() ?? IsMuted;
			IsDeafened = data["deaf"]?.GetValue<bool>() ?? IsDeafened;
			if (data["output"]?["volume"] != null)
			{
				OutputVolume = data["output"]!["volume"]!.GetValue<float>();
			}
			RaiseState();
		}
		else if (string.Equals(evt, "SPEAKING_START", StringComparison.OrdinalIgnoreCase))
		{
			string? uid = data?["user_id"]?.GetValue<string>();
			if (string.Equals(uid, _userId, StringComparison.Ordinal))
			{
				IsSpeaking = true;
				RaiseState();
			}
		}
		else if (string.Equals(evt, "SPEAKING_STOP", StringComparison.OrdinalIgnoreCase))
		{
			string? uid = data?["user_id"]?.GetValue<string>();
			if (string.Equals(uid, _userId, StringComparison.Ordinal))
			{
				IsSpeaking = false;
				RaiseState();
			}
		}
	}

	private Task<JsonNode?> SendCommandAsync(string cmd, JsonObject args, string? evt = null) =>
		SendCommandAsync(cmd, args, CancellationToken.None, CommandTimeout, evt);

	private async Task<JsonNode?> SendCommandAsync(
		string cmd,
		JsonObject args,
		CancellationToken ct,
		TimeSpan timeout,
		string? evt = null)
	{
		string nonce = Guid.NewGuid().ToString("N");
		TaskCompletionSource<JsonNode?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (_gate)
		{
			_pending[nonce] = tcs;
		}
		JsonObject payload = new()
		{
			["cmd"] = cmd,
			["args"] = args,
			["nonce"] = nonce
		};
		if (!string.IsNullOrWhiteSpace(evt))
		{
			payload["evt"] = evt;
		}
		await WriteFrameAsync(OpFrame, payload, ct);
		using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeoutCts.CancelAfter(timeout);
		try
		{
			return await tcs.Task.WaitAsync(timeoutCts.Token);
		}
		catch
		{
			lock (_gate)
			{
				_pending.Remove(nonce);
			}
			throw;
		}
	}

	private async Task WriteFrameAsync(int opcode, JsonObject payload, CancellationToken ct)
	{
		NamedPipeClientStream pipe;
		lock (_gate)
		{
			pipe = _pipe ?? throw new InvalidOperationException("Discord pipe missing");
		}
		byte[] json = Encoding.UTF8.GetBytes(payload.ToJsonString());
		byte[] header = new byte[8];
		BitConverter.TryWriteBytes(header.AsSpan(0, 4), opcode);
		BitConverter.TryWriteBytes(header.AsSpan(4, 4), json.Length);
		await pipe.WriteAsync(header, ct);
		await pipe.WriteAsync(json, ct);
		await pipe.FlushAsync(ct);
	}

	private async Task<JsonNode?> ReadFrameAsync(CancellationToken ct)
	{
		NamedPipeClientStream pipe;
		lock (_gate)
		{
			pipe = _pipe ?? throw new InvalidOperationException("Discord pipe missing");
		}
		byte[] header = new byte[8];
		await ReadExactAsync(pipe, header, ct);
		int opcode = BitConverter.ToInt32(header, 0);
		int length = BitConverter.ToInt32(header, 4);
		if (length < 0 || length > 2_000_000)
		{
			throw new InvalidOperationException("Discord frame too large");
		}
		byte[] body = new byte[length];
		if (length > 0)
		{
			await ReadExactAsync(pipe, body, ct);
		}
		if (opcode == OpPing)
		{
			await WriteRawAsync(pipe, OpPong, body, ct);
			return await ReadFrameAsync(ct);
		}
		if (opcode == OpClose)
		{
			return null;
		}
		if (opcode != OpFrame && opcode != OpHandshake)
		{
			return await ReadFrameAsync(ct);
		}
		string text = Encoding.UTF8.GetString(body);
		return JsonNode.Parse(text);
	}

	private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
	{
		int offset = 0;
		while (offset < buffer.Length)
		{
			int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
			if (read <= 0)
			{
				throw new EndOfStreamException();
			}
			offset += read;
		}
	}

	private static async Task WriteRawAsync(Stream stream, int opcode, byte[] body, CancellationToken ct)
	{
		byte[] header = new byte[8];
		BitConverter.TryWriteBytes(header.AsSpan(0, 4), opcode);
		BitConverter.TryWriteBytes(header.AsSpan(4, 4), body.Length);
		await stream.WriteAsync(header, ct);
		if (body.Length > 0)
		{
			await stream.WriteAsync(body, ct);
		}
		await stream.FlushAsync(ct);
	}

	private void ClearConnection()
	{
		lock (_gate)
		{
			foreach (TaskCompletionSource<JsonNode?> tcs in _pending.Values)
			{
				tcs.TrySetCanceled();
			}
			_pending.Clear();
			try
			{
				_pipe?.Dispose();
			}
			catch
			{
			}
			_pipe = null;
		}
		_authenticated = false;
		_userId = null;
		_voiceChannelId = null;
		IsSpeaking = false;
	}

	private void RaiseState() => StateChanged?.Invoke(this, EventArgs.Empty);

	private static string TokenPath() =>
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar", "discord_rpc_token");

	private static string? LoadToken()
	{
		try
		{
			string path = TokenPath();
			return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
		}
		catch
		{
			return null;
		}
	}

	private static void SaveToken(string? token)
	{
		try
		{
			string path = TokenPath();
			string? dir = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(dir))
			{
				Directory.CreateDirectory(dir);
			}
			if (string.IsNullOrWhiteSpace(token))
			{
				if (File.Exists(path))
				{
					File.Delete(path);
				}
				return;
			}
			File.WriteAllText(path, token);
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		try
		{
			_loopCts?.Cancel();
			_sessionCts?.Cancel();
		}
		catch
		{
		}
		ClearConnection();
		_loopCts?.Dispose();
		_sessionCts?.Dispose();
		_http.Dispose();
	}
}
