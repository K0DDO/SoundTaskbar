using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SoundTaskbar.Helpers;

internal static class AppIconLoader
{
	private const int OutputSize = 16;

	private static readonly ConcurrentDictionary<string, BitmapImage?> ImageCache = new ConcurrentDictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

	private static readonly ConcurrentDictionary<string, string?> ExeCache = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public static Task<BitmapImage?> TryLoadAsync(string? appId)
	{
		return Task.Run(() => TryLoad(appId));
	}

	public static BitmapImage? TryLoad(string? appId)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return null;
		}
		if (ImageCache.TryGetValue(appId, out BitmapImage value))
		{
			return value;
		}
		BitmapImage bitmapImage = null;
		try
		{
			string text = ResolveExecutable(appId);
			if (text == null || !File.Exists(text))
			{
				ImageCache[appId] = null;
				return null;
			}
			using Icon icon = Icon.ExtractAssociatedIcon(text);
			if (icon == null)
			{
				ImageCache[appId] = null;
				return null;
			}
			using Bitmap source = icon.ToBitmap();
			using Bitmap bitmap = ToMonochromeWhite(source, 16);
			using MemoryStream memoryStream = new MemoryStream();
			bitmap.Save(memoryStream, ImageFormat.Png);
			memoryStream.Position = 0L;
			bitmapImage = new BitmapImage();
			bitmapImage.BeginInit();
			bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
			bitmapImage.StreamSource = memoryStream;
			bitmapImage.DecodePixelWidth = 16;
			bitmapImage.EndInit();
			((Freezable)bitmapImage).Freeze();
		}
		catch
		{
			bitmapImage = null;
		}
		ImageCache[appId] = bitmapImage;
		return bitmapImage;
	}

	private static Bitmap ToMonochromeWhite(Bitmap source, int size)
	{
		using Bitmap bitmap = new Bitmap(source, size, size);
		Bitmap bitmap2 = new Bitmap(size, size, PixelFormat.Format32bppArgb);
		for (int i = 0; i < size; i++)
		{
			for (int j = 0; j < size; j++)
			{
				Color pixel = bitmap.GetPixel(j, i);
				if (pixel.A < 8)
				{
					bitmap2.SetPixel(j, i, Color.Transparent);
					continue;
				}
				int val = (int)(0.299 * (double)(int)pixel.R + 0.587 * (double)(int)pixel.G + 0.114 * (double)(int)pixel.B);
				int alpha = Math.Clamp(pixel.A * Math.Max(val, 40) / 255, 0, 255);
				bitmap2.SetPixel(j, i, Color.FromArgb(alpha, 242, 244, 247));
			}
		}
		return bitmap2;
	}

	private static string? ResolveExecutable(string appId)
	{
		if (ExeCache.TryGetValue(appId, out string value))
		{
			return value;
		}
		string text = appId.Trim();
		string text2 = text.ToLowerInvariant();
		string text3 = null;
		if (text2.EndsWith(".exe", StringComparison.Ordinal) && File.Exists(text))
		{
			text3 = text;
		}
		else
		{
			string text4 = GuessProcessNeedle(text2);
			if (text4.Length > 0)
			{
				Process[] processes = Process.GetProcesses();
				foreach (Process process in processes)
				{
					try
					{
						string processName = process.ProcessName;
						if (processName.Contains(text4, StringComparison.OrdinalIgnoreCase) || text4.Contains(processName, StringComparison.OrdinalIgnoreCase))
						{
							string text5 = process.MainModule?.FileName;
							if (!string.IsNullOrWhiteSpace(text5) && File.Exists(text5))
							{
								text3 = text5;
								break;
							}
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
		}
		ExeCache[appId] = text3;
		return text3;
	}

	private static string GuessProcessNeedle(string appIdLower)
	{
		if (appIdLower.Contains("spotify", StringComparison.Ordinal))
		{
			return "spotify";
		}
		if (appIdLower.Contains("chrome", StringComparison.Ordinal))
		{
			return "chrome";
		}
		if (appIdLower.Contains("msedge", StringComparison.Ordinal) || appIdLower.Contains("microsoftedge", StringComparison.Ordinal))
		{
			return "msedge";
		}
		if (MediaKindHelper.IsFirefoxAppId(appIdLower)
		    || appIdLower.Contains("firefox", StringComparison.Ordinal)
		    || appIdLower.Contains("308046b0af4a39cb", StringComparison.Ordinal))
		{
			return "firefox";
		}
		if (appIdLower.Contains("yandex", StringComparison.Ordinal))
		{
			return "yandex";
		}
		if (appIdLower.Contains("vlc", StringComparison.Ordinal))
		{
			return "vlc";
		}
		int num = appIdLower.IndexOf('!');
		string text = ((num > 0) ? appIdLower.Substring(0, num) : appIdLower);
		int num2 = text.IndexOf('_');
		if (num2 > 0)
		{
			text = text.Substring(0, num2);
		}
		int num3 = text.LastIndexOf('.');
		if (num3 >= 0 && num3 < text.Length - 1)
		{
			text = text.Substring(num3 + 1);
		}
		return (text.Length >= 3) ? text : string.Empty;
	}
}
