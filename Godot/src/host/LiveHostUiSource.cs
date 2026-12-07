using System.Collections.Generic;
using Refii.Ui;

namespace Refii.Host;

/// <summary>
/// Shared live guest-backed <see cref="Engine_UiSource"/> forwarding HUD, screen fade, languages,
/// achievements, and stated GUI calls directly from <see cref="HostBridge"/>.
/// </summary>
public sealed class LiveHostUiSource : Engine_UiSource
{
	public static void Install() => Current = new LiveHostUiSource();

	public override bool IsLive => true;

	public override Engine_UiModel.ScreenFade GetScreenFade() => HostBridge.GetScreenFade();

	public override Dictionary<uint, float> GetHudMeters() => HostBridge.GetHudMeters();

	public override Dictionary<uint, Engine_UiSource.HudPulser> GetHudPulsers() => HostBridge.GetHudPulsers();

	public override Dictionary<uint, string> GetHudTexts() => HostBridge.GetHudTexts();

	/// <summary>
	/// Populates the caller's HUD dictionaries in place so HUD frames allocate zero temporary
	/// <see cref="Dictionary{TKey,TValue}"/> objects across Fable 2 and Fable 3.
	/// </summary>
	public override bool FillHud(Dictionary<uint, float> meters,
		Dictionary<uint, Engine_UiSource.HudPulser> pulsers, Dictionary<uint, string> texts,
		Dictionary<uint, float> scriptMeters, Dictionary<uint, uint> scriptTexts)
	{
		HostBridge.FillHudMeters(meters);
		HostBridge.FillHudPulsers(pulsers);
		HostBridge.FillHudTexts(texts);
		scriptMeters.Clear();
		scriptTexts.Clear();
		return true;
	}

	public override List<Engine_UiModel.Language> GetLanguages() => HostBridge.GetLanguages();

	public override Engine_UiModel.AchievementUnlock[] GetAchievementUnlocks(ulong afterSequence, int max = 16) =>
		HostBridge.GetAchievementUnlocks(afterSequence, max);

	public override byte[]? GetTitleXdbf() => HostBridge.GetTitleXdbf();

	public override void SetSaveAchievementUnlocks(string table) => HostBridge.SetSaveAchievementUnlocks(table);

	public override System.Collections.Generic.List<Engine_UiModel.AchievementBinding> GetAchievementBindings(ulong afterSerial) =>
		HostBridge.GetAchievementBindings(afterSerial);

	public override uint GetAchievementsUiRequests() => HostBridge.GetAchievementsUiRequests();

	public override List<Engine_UiModel.GuiNativeCall> TakeGuiNativeCalls() => HostBridge.TakeGuiNativeCalls();

	public override (ulong Intercepted, uint Pending, uint Named) GuiNativeCounters() => HostBridge.GuiNativeCounters();
}
