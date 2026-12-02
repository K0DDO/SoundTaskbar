using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SoundTaskbar.Services;

public sealed class AppVolumeService : Abstractions.IAppVolumeGateway
{
	private sealed class SessionList : List<AudioSessionControl>, IDisposable
	{
		public void Dispose()
		{
			using (List<AudioSessionControl>.Enumerator enumerator = GetEnumerator())
			{
				while (enumerator.MoveNext())
				{
					AudioSessionControl current = enumerator.Current;
					try
					{
						current.Dispose();
					}
					catch
					{
					}
				}
			}
			Clear();
		}
	}

	private const int ProcessNameCacheMs = 500;

	private const int SessionRefreshMs = 400;

	private const int PidNameCacheMs = 2500;

	private const int SessionPidCacheMs = 2000;

	private readonly object _gate = new object();

	private readonly ConcurrentDictionary<string, string[]> _tokenCache = new ConcurrentDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<uint, (string Name, long Ticks)> _pidNameCache = new();

	private readonly Dictionary<string, (int[] Pids, long Ticks)> _sessionPidCache = new(StringComparer.OrdinalIgnoreCase);

	private MMDeviceEnumerator? _enumerator;

	private MMDevice? _device;

	private long _lastRefreshTicks;

	private long _processNamesTicks;

	private HashSet<string>? _processNames;

	private bool _disposed;

	public AppVolumeState GetState(string? appId, bool forceRefresh = false)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return AppVolumeState.Missing;
		}
		lock (_gate)
		{
			EnsureDevice(forceRefresh);
			using SessionList sessionList = FindMatchingSessions(appId);
			if (sessionList.Count == 0)
			{
				return AppVolumeState.Missing;
			}
			AudioSessionControl audioSessionControl = null;
			float num = float.MinValue;
			float num2 = 0f;
			bool anyActive = false;
			foreach (AudioSessionControl item in sessionList)
			{
				if (IsSessionActive(item))
				{
					anyActive = true;
				}
				float num3 = ReadPeak(item);
				if (num3 > num2)
				{
					num2 = num3;
				}
				float num4 = Score(item, num3);
				if (num4 >= num)
				{
					num = num4;
					audioSessionControl = item;
				}
			}
			if (audioSessionControl == null)
			{
				return AppVolumeState.Missing;
			}
			ReadMaster(out float masterVolume, out bool masterMuted);
			return new AppVolumeState(
				Found: true,
				audioSessionControl.SimpleAudioVolume.Volume,
				audioSessionControl.SimpleAudioVolume.Mute,
				Math.Clamp(num2, 0f, 1f),
				anyActive,
				masterVolume,
				masterMuted);
		}
	}

	public bool TrySetVolume(string? appId, float volume)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return false;
		}
		volume = Math.Clamp(volume, 0f, 1f);
		lock (_gate)
		{
			// Never RefreshSessions on the hot slider path — that stalls the UI thread.
			EnsureDevice(forceRefresh: false);
			if (TrySetVolumeByCachedPids(appId, volume))
			{
				return true;
			}
			using SessionList sessionList = FindMatchingSessions(appId);
			if (sessionList.Count == 0)
			{
				_sessionPidCache.Remove(appId);
				return false;
			}
			CacheSessionPids(appId, sessionList);
			foreach (AudioSessionControl item in sessionList)
			{
				item.SimpleAudioVolume.Volume = volume;
				if (volume > 0.001f && item.SimpleAudioVolume.Mute)
				{
					item.SimpleAudioVolume.Mute = false;
				}
			}
			return true;
		}
	}

	public bool TryToggleMute(string? appId)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return false;
		}
		lock (_gate)
		{
			EnsureDevice(forceRefresh: false);
			using SessionList sessionList = FindMatchingSessions(appId);
			if (sessionList.Count == 0)
			{
				_sessionPidCache.Remove(appId);
				return false;
			}
			CacheSessionPids(appId, sessionList);
			bool mute = !sessionList[0].SimpleAudioVolume.Mute;
			foreach (AudioSessionControl item in sessionList)
			{
				item.SimpleAudioVolume.Mute = mute;
			}
			return true;
		}
	}

	public bool IsAppRunning(string? appId)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return false;
		}
		string[] tokens = GetTokens(appId);
		HashSet<string> cachedProcessNames = GetCachedProcessNames();
		if (cachedProcessNames == null)
		{
			return true;
		}
		foreach (string item in cachedProcessNames)
		{
			if (IsMatch(tokens, appId, item, string.Empty))
			{
				return true;
			}
		}
		return false;
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		lock (_gate)
		{
			_device?.Dispose();
			_device = null;
			_enumerator?.Dispose();
			_enumerator = null;
			_processNames = null;
		}
	}

	private HashSet<string>? GetCachedProcessNames()
	{
		long tickCount = Environment.TickCount64;
		lock (_gate)
		{
			if (_processNames != null && tickCount - _processNamesTicks < 500)
			{
				return _processNames;
			}
		}
		HashSet<string> hashSet;
		try
		{
			Process[] processes = Process.GetProcesses();
			hashSet = new HashSet<string>(processes.Length, StringComparer.OrdinalIgnoreCase);
			Process[] array = processes;
			foreach (Process process in array)
			{
				try
				{
					string processName = process.ProcessName;
					if (!string.IsNullOrEmpty(processName))
					{
						hashSet.Add(processName);
					}
				}
				catch
				{
				}
				finally
				{
					process.Dispose();
				}
			}
		}
		catch
		{
			return null;
		}
		lock (_gate)
		{
			_processNames = hashSet;
			_processNamesTicks = tickCount;
			return _processNames;
		}
	}

	private void EnsureDevice(bool forceRefresh = false)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_enumerator == null)
		{
			_enumerator = new MMDeviceEnumerator();
		}
		if (_device == null)
		{
			_device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
		}
		long tickCount = Environment.TickCount64;
		if (forceRefresh || tickCount - _lastRefreshTicks >= 400)
		{
			_device.AudioSessionManager.RefreshSessions();
			_lastRefreshTicks = tickCount;
		}
	}

	private SessionList FindMatchingSessions(string appId)
	{
		SessionList sessionList = new SessionList();
		if (_device == null)
		{
			return sessionList;
		}
		string[] tokens = GetTokens(appId);
		SessionCollection sessions = _device.AudioSessionManager.Sessions;
		for (int i = 0; i < sessions.Count; i++)
		{
			AudioSessionControl audioSessionControl = sessions[i];
			try
			{
				int state = (int)audioSessionControl.State;
				if (state == 2)
				{
					audioSessionControl.Dispose();
					continue;
				}
				uint getProcessID = audioSessionControl.GetProcessID;
				string processName;
				string displayName;
				if (getProcessID == 0)
				{
					audioSessionControl.Dispose();
				}
				else if (!TryDescribe(getProcessID, audioSessionControl, out processName, out displayName) || !IsMatch(tokens, appId, processName, displayName))
				{
					audioSessionControl.Dispose();
				}
				else
				{
					sessionList.Add(audioSessionControl);
				}
			}
			catch
			{
				try
				{
					audioSessionControl.Dispose();
				}
				catch
				{
				}
			}
		}
		return sessionList;
	}

	private static float Score(AudioSessionControl session, float peak)
	{
		float num = peak;
		if (IsSessionActive(session))
		{
			num += 2f;
		}
		return num;
	}

	private static bool IsSessionActive(AudioSessionControl session)
	{
		try
		{
			return session.State == AudioSessionState.AudioSessionStateActive;
		}
		catch
		{
			return false;
		}
	}

	private static float ReadPeak(AudioSessionControl session)
	{
		try
		{
			return Math.Clamp(session.AudioMeterInformation.MasterPeakValue, 0f, 1f);
		}
		catch
		{
			return 0f;
		}
	}

	private void ReadMaster(out float volume, out bool muted)
	{
		volume = 1f;
		muted = false;
		if (_device == null)
		{
			return;
		}
		try
		{
			AudioEndpointVolume endpoint = _device.AudioEndpointVolume;
			volume = Math.Clamp(endpoint.MasterVolumeLevelScalar, 0f, 1f);
			muted = endpoint.Mute;
		}
		catch
		{
			volume = 1f;
			muted = false;
		}
	}

	private bool TrySetVolumeByCachedPids(string appId, float volume)
	{
		if (!_sessionPidCache.TryGetValue(appId, out (int[] Pids, long Ticks) entry)
		    || Environment.TickCount64 - entry.Ticks >= SessionPidCacheMs
		    || entry.Pids.Length == 0
		    || _device == null)
		{
			return false;
		}

		HashSet<int> want = new(entry.Pids);
		SessionCollection sessions = _device.AudioSessionManager.Sessions;
		bool any = false;
		for (int i = 0; i < sessions.Count; i++)
		{
			AudioSessionControl session = sessions[i];
			try
			{
				int pid = (int)session.GetProcessID;
				if (!want.Contains(pid))
				{
					session.Dispose();
					continue;
				}
				session.SimpleAudioVolume.Volume = volume;
				if (volume > 0.001f && session.SimpleAudioVolume.Mute)
				{
					session.SimpleAudioVolume.Mute = false;
				}
				any = true;
				session.Dispose();
			}
			catch
			{
				try
				{
					session.Dispose();
				}
				catch
				{
				}
			}
		}
		if (!any)
		{
			_sessionPidCache.Remove(appId);
		}
		return any;
	}

	private void CacheSessionPids(string appId, SessionList sessions)
	{
		int[] pids = new int[sessions.Count];
		for (int i = 0; i < sessions.Count; i++)
		{
			try
			{
				pids[i] = (int)sessions[i].GetProcessID;
			}
			catch
			{
				pids[i] = 0;
			}
		}
		_sessionPidCache[appId] = (pids, Environment.TickCount64);
	}

	private bool TryDescribe(uint pid, AudioSessionControl session, out string processName, out string displayName)
	{
		processName = string.Empty;
		displayName = session.DisplayName ?? string.Empty;
		long now = Environment.TickCount64;
		if (_pidNameCache.TryGetValue(pid, out (string Name, long Ticks) cached)
		    && now - cached.Ticks < PidNameCacheMs
		    && !string.IsNullOrWhiteSpace(cached.Name))
		{
			processName = cached.Name;
			return true;
		}
		try
		{
			using Process process = Process.GetProcessById((int)pid);
			processName = process.ProcessName ?? string.Empty;
			if (!string.IsNullOrWhiteSpace(processName))
			{
				_pidNameCache[pid] = (processName, now);
				return true;
			}
		}
		catch
		{
			_pidNameCache.Remove(pid);
		}
		return !string.IsNullOrWhiteSpace(displayName);
	}

	private string[] GetTokens(string appId)
	{
		return _tokenCache.GetOrAdd(appId, (string id) => BuildTokens(id));
	}

	private static string[] BuildTokens(string appId)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		string text = appId.Trim();
		AddToken(hashSet, text);
		string text2;
		if (!text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			text2 = text;
		}
		else
		{
			string text3 = text;
			text2 = text3.Substring(0, text3.Length - 4);
		}
		string text4 = text2;
		AddToken(hashSet, text4);
		if (text4.Contains('!', StringComparison.Ordinal))
		{
			AddToken(hashSet, text4.Split('!')[^1]);
		}
		if (text4.Contains('_', StringComparison.Ordinal))
		{
			AddToken(hashSet, text4.Split('_')[0]);
		}
		string text5 = (text4.Contains('!', StringComparison.Ordinal) ? text4.Split('!')[^1] : text4);
		if (text5.Contains('_', StringComparison.Ordinal))
		{
			text5 = text5.Split('_')[0];
		}
		if (text5.Contains('.', StringComparison.Ordinal))
		{
			AddToken(hashSet, text5.Split('.')[^1]);
		}
		Helpers.MediaKindHelper.AddProcessMatchAliases(appId, hashSet);
		return hashSet.ToArray();
	}

	private static void AddToken(HashSet<string> set, string token)
	{
		if (token.Length >= 2)
		{
			set.Add(token);
		}
	}

	private static bool IsMatch(string[] tokens, string appId, string processName, string displayName)
	{
		if (processName.Length == 0 && displayName.Length == 0)
		{
			return false;
		}
		if (appId.Contains(processName, StringComparison.OrdinalIgnoreCase) || processName.Contains(StripExe(appId), StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		foreach (string text in tokens)
		{
			if (processName.Contains(text, StringComparison.OrdinalIgnoreCase) || text.Contains(processName, StringComparison.OrdinalIgnoreCase) || (displayName.Length > 0 && displayName.Contains(text, StringComparison.OrdinalIgnoreCase)))
			{
				return true;
			}
		}
		return false;
	}

	private static string StripExe(string value)
	{
		string result;
		if (!value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			result = value;
		}
		else
		{
			result = value.Substring(0, value.Length - 4);
		}
		return result;
	}
}
