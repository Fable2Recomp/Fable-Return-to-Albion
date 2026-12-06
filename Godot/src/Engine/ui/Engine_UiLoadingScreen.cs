namespace Refii.Ui;

/// <summary>
/// Whether a loading screen is up, as the running title states it: Fable 2's while the guest's loading
/// screen stands or our cover holds over a world build (<c>GameLoadingScreen.IsShowing</c>), Fable 3's while
/// the guest's loading screen is stated with its cover above zero (<c>Fable3LoadingScreen</c>). Read where
/// play must not be assumed under a loading picture (the debug channel's <c>gameplay</c> wait).
/// </summary>
public static class Engine_UiLoadingScreen
{
	/// <summary>A loading screen is on screen.</summary>
	public static bool Up { get; set; }

	/// <summary>The loading screen's canvas layer in both titles: over the UI (5) and the screen fade (7), under the videos (10).</summary>
	public const int Layer = 8;

	/// <summary>
	/// Where a console surface stands while a loading screen is <see cref="Up"/>: over <see cref="Layer"/>, under the
	/// videos. The console draws its own UI (a system message box, XamShowMessageBoxUI) over the title's whole frame,
	/// its loading screen included, and a box that takes the pad must be seen; Refii's own boxes ask in the console's
	/// place and stand with it.
	/// </summary>
	public const int ConsoleLayer = Layer + 1;
}
