namespace Refii.Ui;

using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// The picture of a loading screen that shows the game frame (Fable 2's fixed-art save screen, Fable 3's screenshot
/// kinds): the world as the frame drew it, with no UI in it. Godot owns the frame, so the picture is our own frame:
/// the loading screen's layer and the title's UI layer stand out of one frame, which is read back once drawn
/// (<c>RenderingServer.FramePostDraw</c>), and the layers come back.
/// </summary>
/// <remarks>
/// Why without the UI: both guests close the box that asked before the screen is made, and take their picture from
/// the world's render scene. Fable 2: Yes on the save question exits the screen before the save (sub_826A7738:
/// `bl lhGuiManager_ExitScreen` 0x826A7810, the save `bl sub_82445398` 0x826A7854; disc sub_82413988: 0x82413A60,
/// 0x82413AA4). Fable 3: the Options box's yes (sub_825F6D90) runs the box's vf+8 close (`bctrl` TU3 0x825F6F80 /
/// disc 0x825CC0E8) before the save (`bl sub_822F8940` TU3 0x825F6FF4 / disc `bl sub_822F5098` 0x825CC10C) makes
/// the screen; a kind-10 create asks for the grab (sub_8230CB30 `cmpwi 0xA`, the request's mode 1 at 0x8230CB98, disc
/// sub_82308160), and the grab layer (`off_820E62D4`, `Art\GUI\Persistant\Screenshot.tex`) is added to the world's
/// render scene, not the GUI's (sub_824F1E48: `RenderScene_AddObject(layer, **(game->vf20()+4), 1)` 0x824F1ED0;
/// the GUI scene is sub_821FE050's, mode 4). A box still on our screen in that frame is one the guest has already
/// closed, drawn a frame late.
/// One still at a time: a new one, or <see cref="Drop"/>, cancels the one in flight and brings its layers back.
/// </remarks>
public static class Engine_UiLoadingStill
{
	/// <summary>A still is being taken: a title's UI owner keeps its layer out of this frame while it is.</summary>
	public static bool Taking { get; private set; }

	private static readonly List<CanvasLayer> Hidden = new();
	private static int _asked;

	/// <summary>Whether the still asked as <paramref name="asked"/> is still the one wanted when the frame is drawn.</summary>
	public static bool Lands(int asked, int latest) => asked == latest;

	/// <summary>
	/// Hides <paramref name="layers"/> (those visible now) for the rest of this frame, reads the frame back once it
	/// is drawn and hands it to <paramref name="taken"/> (null when it does not read back), then shows them again.
	/// </summary>
	public static async void Take(Node owner, IEnumerable<CanvasLayer?> layers, Action<Texture2D?> taken)
	{
		Drop();
		int asked = _asked;
		Taking = true;
		foreach (CanvasLayer? layer in layers)
		{
			if (layer is not null && GodotObject.IsInstanceValid(layer) && layer.Visible)
			{
				layer.Visible = false;
				Hidden.Add(layer);
			}
		}

		await owner.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		if (!Lands(asked, _asked))
		{
			return;
		}

		Texture2D? frame = GodotObject.IsInstanceValid(owner) ? ReadBack(owner.GetViewport()) : null;
		ShowHidden();
		taken(frame);
	}

	/// <summary>Cancels the still in flight, if any, and brings its layers back.</summary>
	public static void Drop()
	{
		++_asked;
		ShowHidden();
	}

	private static void ShowHidden()
	{
		Taking = false;
		foreach (CanvasLayer layer in Hidden)
		{
			if (GodotObject.IsInstanceValid(layer))
			{
				layer.Visible = true;
			}
		}

		Hidden.Clear();
	}

	private static Texture2D? ReadBack(Viewport? viewport)
	{
		Image? frame = viewport?.GetTexture()?.GetImage();
		return frame is null || frame.IsEmpty() ? null : Refii.Textures.Engine_TextureUpload.CreateFromImageSafe(frame);
	}
}
