using System.Collections.Generic;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

public readonly record struct PairPlan(PairKind Kind, MediaSessionSnapshot Primary, IReadOnlyList<MediaSessionSnapshot> SideSessions, double WidgetWidth);
