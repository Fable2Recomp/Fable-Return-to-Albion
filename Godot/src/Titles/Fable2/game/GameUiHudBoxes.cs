using System.Globalization;
using Godot;
using Refii.Host;
using Refii.Ui;

namespace Refii.Titles.Fable2;

/// <summary>
/// THE HUD BOXES' CALIBRATED RANGE, stated to the guest. Each expandable box calibrates the range its text is wrapped and
/// paged in (TU1 `sub_8218C9C0`, disc `sub_8218C750`): 100 × the scale up the box element's chain with its meters at 100
/// (max) and at 0 (min). Godot plays `hud.bgf`, so Godot measures it (<see cref="Engine_UiTextBoxFit.BoxExtents"/>) and
/// states it as `HudBox:&lt;name&gt;:&lt;min x&gt;:&lt;min y&gt;:&lt;max x&gt;:&lt;max y&gt;`; the calibration stores that
/// (hud_box_calibration_stated.cpp) and holds until it has it. The subtitler wraps at the Subtitles max (TU1
/// `sub_827E8560`, `bl sub_823FE740` 0x827E85E8) and pages every third line (0x827E88A8).
/// </summary>
public partial class GameUi
{
	private static void StateHudBoxes(Engine_UiScreen screen, Engine_UiBindings bindings)
	{
		foreach ((string name, float minX, float minY, float maxX, float maxY) in Engine_UiTextBoxFit.BoxExtents(screen, bindings))
		{
			HostBridge.PostFrontEndAction(string.Create(CultureInfo.InvariantCulture,
				$"HudBox:{name}:{minX:R}:{minY:R}:{maxX:R}:{maxY:R}"));
			GD.Print($"[hud] box '{name}': min ({minX:R}, {minY:R}) max ({maxX:R}, {maxY:R}) — stated");
		}
	}
}
