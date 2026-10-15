from pathlib import Path

path = Path(r"C:\Users\dima4ka\Documents\VScode\SoundTaskbar\src\SoundTaskbar\MainWindow.xaml.cs")
lines = path.read_text(encoding="utf-8").splitlines(keepends=True)


def find_sig(sig: str, start: int = 0) -> int:
	for i in range(start, len(lines)):
		if lines[i].startswith(sig):
			return i
	return -1


def method_end(start: int) -> int:
	i = start + 1
	while i < len(lines) and "{" not in lines[i]:
		i += 1
	depth = 0
	while i < len(lines):
		depth += lines[i].count("{") - lines[i].count("}")
		i += 1
		if depth == 0:
			return i
	return len(lines)


remove_sigs = [
	"\tprivate Task RunLyricsClockAsync(",
	"\tprivate async Task MorphLyricsPrimaryAsync(",
	"\tprivate async Task MorphParkedIntoDividerAsync(",
	"\tprivate async Task MorphLyricsRailAsync(",
	"\tprivate async Task BeginLyricsSequenceAsync(",
	"\tprivate async Task PresentVideoNoLyricsFromParkedAsync(",
	"\tprivate async Task EnterLyricsViaWipeAsync(",
	"\tprivate async Task RunLyricsColdStartRevealAsync(",
	"\tprivate async Task RevealLyricsRailWhenReadyAsync(",
	"\tprivate async Task PresentVideoNoLyricsNoticeAndRestoreAsync(",
	"\tprivate async Task DismissLyricsTextThenRestorePrimaryAsync(",
	"\tprivate async Task RestoreLayoutAfterLyricsRailCollapsedAsync(",
	"\tprivate async Task RunLyricsVideoNoticeFromSteadyAsync(",
	"\tprivate void CommitLyricsSequenceShell(",
	"\tprivate void SnapLyricsPrimaryClosed(",
]

ranges: list[tuple[int, int, str]] = []
for sig in remove_sigs:
	s = find_sig(sig)
	if s < 0:
		print("MISS", sig.strip()[:60])
		continue
	e = method_end(s)
	ranges.append((s, e, sig.strip()[:50]))
	print(f"Remove {s+1}-{e}: {sig.strip()[:50]}")

extra_replacements: dict[tuple[int, int], list[str]] = {}

ms = find_sig("\tprivate void MorphSideChips(")
if ms >= 0:
	me = method_end(ms)
	ranges.append((ms, me, "MorphSideChips-replace"))
	extra_replacements[(ms, me)] = [
		"\tprivate void MorphSideChips(bool animate)\n",
		"\t{\n",
		"\t\t_ = RunPlayPlayMorphMotionAsync(animate);\n",
		"\t}\n",
		"\n",
	]

ap = find_sig("\tprivate void AnimateParkedHost(")
if ap >= 0:
	ae = method_end(ap)
	ranges.append((ap, ae, "AnimateParkedHost-replace"))
	extra_replacements[(ap, ae)] = [
		"\tprivate void AnimateParkedHost(bool open, bool animate, Action? onComplete = null)\n",
		"\t{\n",
		"\t\t_ = RunParkedMotionAsync(open, animate).ContinueWith(_ =>\n",
		"\t\t{\n",
		"\t\t\tDispatcher.BeginInvoke(() => onComplete?.Invoke());\n",
		"\t\t}, TaskScheduler.Default);\n",
		"\t}\n",
		"\n",
	]

aw = find_sig("\tprivate void AnimateWidgetVisibility(")
if aw >= 0:
	awe = method_end(aw)
	ranges.append((aw, awe, "AnimateWidgetVisibility-replace"))
	extra_replacements[(aw, awe)] = [
		"\tprivate void AnimateWidgetVisibility(bool show, Action? onComplete = null)\n",
		"\t{\n",
		"\t\t_ = RunWidgetWipeAsync(show).ContinueWith(_ =>\n",
		"\t\t{\n",
		"\t\t\tDispatcher.BeginInvoke(() => onComplete?.Invoke());\n",
		"\t\t}, TaskScheduler.Default);\n",
		"\t}\n",
		"\n",
	]

ol = find_sig("\tprivate async void OnLyricsSourceRestarting(")
if ol >= 0:
	ole = method_end(ol)
	ranges.append((ol, ole, "OnLyricsSourceRestarting-replace"))
	extra_replacements[(ol, ole)] = [
		"\tprivate async void OnLyricsSourceRestarting(object? sender, EventArgs e)\n",
		"\t{\n",
		"\t\tif (!Dispatcher.CheckAccess())\n",
		"\t\t{\n",
		"\t\t\tDispatcher.Invoke(() => OnLyricsSourceRestarting(sender, e));\n",
		"\t\t\treturn;\n",
		"\t\t}\n",
		"\t\tif (!_layoutReady || !_widgetShown || WidgetRoot.ActualWidth < 1.0)\n",
		"\t\t{\n",
		"\t\t\t_viewModel.CommitLyricsSourceRestart();\n",
		"\t\t\tSnapLyricsRail(0.0);\n",
		"\t\t\tApplyLyricsPrimaryChrome(lyricsChrome: _viewModel.IsLyricsMode);\n",
		"\t\t\treturn;\n",
		"\t\t}\n",
		"\t\tif (_layoutRestarting || _chipDemoteAnimating || _lyricsSequenceBusy || LayoutMotionBusy)\n",
		"\t\t{\n",
		"\t\t\treturn;\n",
		"\t\t}\n",
		"\t\t_layoutRestarting = true;\n",
		"\t\tStopTransientLayoutClocks();\n",
		"\t\ttry\n",
		"\t\t{\n",
		"\t\t\tawait RunLyricsSourceRestartMotionAsync();\n",
		"\t\t}\n",
		"\t\tfinally\n",
		"\t\t{\n",
		"\t\t\t_layoutRestarting = false;\n",
		"\t\t}\n",
		"\t}\n",
		"\n",
	]

ranges.sort(key=lambda x: x[0], reverse=True)
seen: set[int] = set()
new_lines = lines[:]
for s, e, name in ranges:
	if s in seen:
		continue
	seen.add(s)
	repl = extra_replacements.get((s, e))
	if repl is None:
		new_lines[s:e] = ["\n"]
		print("deleted", name, s, e)
	else:
		new_lines[s:e] = repl
		print("replaced", name, s, e)

path.write_text("".join(new_lines), encoding="utf-8")
print("done", len(lines), "->", len(new_lines))
