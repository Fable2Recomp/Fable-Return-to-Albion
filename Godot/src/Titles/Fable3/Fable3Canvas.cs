namespace Refii.Titles.Fable3;

using Refii.Ui;

/// <summary>
/// A 720-high UI canvas for Fable 3's owned surfaces, wired to Fable 3 fonts, string book, and art.
/// </summary>
public abstract partial class Fable3Canvas : Engine_UiCanvasContainer
{
	protected Fable3Canvas()
	{
		CanvasLogTag = "fable3-canvas";
		StringsProvider = static () => Engine_BabelBookWatcher.Current;
		ThemeFactory = static culture => new Engine_UiTheme
		{
			Fonts = Fable3Fonts.For(culture),
			Strings = Engine_BabelBookWatcher.Current,
			Textures = Fable3Art.Load,
		};
	}
}
