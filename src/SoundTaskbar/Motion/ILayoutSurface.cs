namespace SoundTaskbar.Motion;

/// <summary>Host UI that can capture/apply layout frames. Keep WPF specifics behind this.</summary>
public interface ILayoutSurface
{
	LayoutFrame Capture();
	void Apply(in LayoutFrame frame);

	double LyricsPrimaryShell { get; }
	double MeasureParkedChip();
	double MeasureSourceName();

	void SyncLyricsText();
	void StopLyricsCube();
	void CompleteParkedDismiss();
	void OnParkedOpened(bool playPlay, double chip);
	void OnParkedClosed();
	void PrepareParkedChrome(bool playPlay);
	void ApplyPlayPlaySideFrame(double t, double chipWidth, double shellWidth);
	void OnPlayPlayMorphCompleted(bool expand, double chip);
	void AnimatePairName(bool collapse);
	void SettleColdStart();
	void ResetSwapVisuals();
}
