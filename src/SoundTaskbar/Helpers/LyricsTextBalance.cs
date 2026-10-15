using System;
using System.Windows;

namespace SoundTaskbar.Helpers;

internal static class LyricsTextBalance
{
	public static string Balance(string? text, double maxWidthDip, double fontSize)
	{
		if (string.IsNullOrWhiteSpace(text) || maxWidthDip < 8.0)
		{
			return text ?? string.Empty;
		}
		if (text.Contains('\n') || text.Length < 8)
		{
			return text;
		}
		if (TextMeasure.Width(text, fontSize, FontWeights.SemiBold) <= maxWidthDip)
		{
			return text;
		}
		string[] array = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (array.Length < 2)
		{
			return text;
		}
		int length = text.Length;
		double num = (double)length / 2.0;
		double num2 = double.MaxValue;
		string text2 = null;
		for (int i = 1; i < array.Length; i++)
		{
			string text3 = string.Join(' ', array, 0, i);
			string text4 = string.Join(' ', array, i, array.Length - i);
			if (text3.Length != 0 && text4.Length != 0)
			{
				double num3 = TextMeasure.Width(text3, fontSize, FontWeights.SemiBold);
				double num4 = TextMeasure.Width(text4, fontSize, FontWeights.SemiBold);
				double num5 = 0.0;
				if (num3 > maxWidthDip)
				{
					num5 += (num3 - maxWidthDip) * 4.0;
				}
				if (num4 > maxWidthDip)
				{
					num5 += (num4 - maxWidthDip) * 4.0;
				}
				double num6 = Math.Abs(num3 - num4);
				double num7 = Math.Abs((double)text3.Length - num) * 0.35;
				double num8 = 0.0;
				if (i == 1 || i == array.Length - 1)
				{
					num8 += 28.0;
				}
				else if (array[i - 1].Length <= 2 || array[i].Length <= 2)
				{
					num8 += 10.0;
				}
				double num9 = num6 + num7 + num5 + num8;
				if (num9 < num2)
				{
					num2 = num9;
					text2 = text3 + "\n" + text4;
				}
			}
		}
		return text2 ?? text;
	}
}
