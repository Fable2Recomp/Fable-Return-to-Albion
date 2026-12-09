# Camera Sway Reduction

Fable II does not expose the three movement-lean settings used by the Fable: The Lost Chapters
Camera Wobble Remover. This mod stabilizes the host-rendered camera heading instead.

**Keep camera heading while using mouse** is on by default. After each completed camera update, the
host keeps its latest heading (including newly absorbed mouse turns) while continuing to use the
game's camera position and pitch. As the hero moves outside the horizontal dead zone, guest yaw
eases in across a fixed 20-degree ramp to bring the hero back toward the boundary. Direct mouse
turns remain available. Turn it off to use the game's original yaw behavior. This does not change
hero movement or turn rates.

The game's `TrackAmount` positional tracking continues to keep the hero framed. The host-side yaw
filter is what suppresses the unwanted camera rotation.

**Horizontal follow dead zone (degrees)** is 12 degrees by default and can be adjusted from 0 to 25.
Lower values let the camera follow sooner; higher values let the hero move farther from center
before the camera catches up. Camera snaps, teleports, and yaw changes over 45 degrees reset the yaw
reference so a cutscene or area transition does not carry the previous scene's heading into the new
view.

This bundled mod depends on host-side Fable II camera support in the launcher. The `.f2mod` provides
the mod settings; by itself it cannot add the camera hook to an older or unrelated launcher.
