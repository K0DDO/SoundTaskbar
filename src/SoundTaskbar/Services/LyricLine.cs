using System;

namespace SoundTaskbar.Services;

public readonly record struct LyricLine(TimeSpan Start, string Text);
