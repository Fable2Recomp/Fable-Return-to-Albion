using System.Collections.Generic;

namespace Refii.Game;

/// <summary>
/// Optional OS-specific platform glue attached to <see cref="GameWindow"/> (e.g. Android foreground
/// service, Back key, pause-on-away, runtime manifest, touch overlays). Null on standard desktop runs.
/// </summary>
public interface IGamePlatformHost
{
	string StartupFailure { get; }
	string GameDirectoryOverride { get; }
	bool ManagesNativeWindow { get; }
	bool AsyncGuestThread { get; }
	bool UseStartupOverlay { get; }
	string[] ExtraGuestArgs { get; }
	void BeforeGuestInitialize();
	void OnGuestBootStarted(IReadOnlyDictionary<string, string> config);
	void AttachOverlays(GameWindow window);
	void OnWindowProcess(double delta);
	void OnSettingsApplied(GameWindowSettings settings, IReadOnlyDictionary<string, string> config);
	string? FormatFailure(string reason);
}
