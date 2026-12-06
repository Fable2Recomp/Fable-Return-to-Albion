# Minimap

A round map of the region in the top right corner of each player's view, with Fable 2's own region art. North stays up
and the map never moves or zooms; the hero is an arrow that points the way they face.

**M** (the mod wheel on a controller) steps through the sizes, and is rebindable in Options › Controls:
Normal › Bigger › Biggest (mid-screen) › Hidden › Normal.

| Mark | Means |
|---|---|
| white arrow | the hero |
| green | other quests' objectives |
| red | enemies near the hero |
| brown | the dog |

Shops and exits are painted on the art. The dial on the rim is the time of day: day on the left,
night on the right, with the hand over the sun at noon. A place with no map of its own keeps the
last map up without marks. The map shows in play only, not in menus, on loading screens or in
cutscenes. Options › Mods › Minimap has its opacity and size, and the enemies' range.

On a phone the map stands below the touch controls' top row, left of Spells, and a tap on it is M.
Hidden, it leaves a small compass where it was, turning with the camera, its red needle and N
toward north; tap that to bring the map back.

## How it works

`godot/minimap.gd` draws it, from `RefiiHost.minimap(player)`: the data the game's own pause and
world map minimaps plot from, the other quests' objectives among them. `mod/init.lua` publishes what only the guest's Lua can answer, the
clock, the dog (`Refii.player_dog`) and the enemies near the hero, and `minimap_point` puts those on
the map. Alone and on an online machine the map is the player's own, top right. In couch co-op (a local player
two: the shared screen, hybrid, a side-by-side split) there is ONE map for the window at its bottom centre — the
counterpart of the one objective box at the top centre, since the top right is player two's readout there — with
both heroes on it: each arrow in its player's colour with its number (1 gold, 2 red, the partner badges' colours),
turning with its own hero's facing, and both players' marks, each once. It stands between the two halves' hotbars
in a side-by-side split and above the hotbar on one shared view, and hides while a wheel is up on a shared view;
either player's M steps it. A stacked split keeps one map per half, top right, sized by the half's smaller side.
Each player's M steps their own map; the marks are each player's own (`minimap.<p>.*`, published by
`mod/init.lua` for each player played here), and the compass turns with that player's own camera
(`camera_pose`). Its text is in `language/<culture>/text`.
