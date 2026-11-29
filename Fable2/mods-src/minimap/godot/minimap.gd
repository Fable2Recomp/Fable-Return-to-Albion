extends Node
## Minimap: the region's map in a round frame, north up, the hero an arrow that points.
##
## The art, the hero's place and the other quests' objectives come from the host (minimap(player), the
## game's own region map data); the dog and the enemies near are mod/init.lua's, put on the map by
## minimap_point. The map never moves
## or zooms, only the marks on it do: it is the whole region, north up, so every hero in the level is on it (a
## mark off the art is held at the rim, pointing its way). Three layouts:
##   ALONE and on an ONLINE machine: the player's own map in the top right of the window, below any HUD piece drawn
##   there now (hud_occupied: a long hint line along the top reaches the corner).
##   COUCH, a local player two present, the shared screen, hybrid and a SIDE-BY-SIDE split: ONE map for the window at
##   its BOTTOM CENTRE — the counterpart of the one objective box at the top centre; the top right is player two's
##   readout there. Both heroes on it, each arrow in its player's colour with its number (1 gold, 2 red: the colours
##   of the game's own partner badges), turning with its own hero's facing (the game's map data, as alone); the
##   marks of both players, each once. Either player's M steps it. Hidden while an expression or mods' wheel is up
##   on a shared screen (the wheel stands at the window's centre).
##   A STACKED split: one map per half, in the top right of the half (the readouts are on the left there), sized by
##   the smaller of the half's width and height.
## M steps Normal > Bigger > Biggest (mid-view) > Hidden. A place with no map of its own keeps the last one up,
## without marks. Shows in play only: not in the pause or the menus, not through a level change and not in that
## player's cutscene.
##
## ON A TOUCHSCREEN (touch_mode) a tap on the map is M (touch_area), and it stands lower, clear of the
## touch controls' top row of pills and of Spells at the right edge; hidden, a small compass stays where
## it was, and a tap on that brings it back.

const SIZES := [0.23, 0.35, 0.57]                 # diameters, of the screen's height
const CORNERS := [Vector2(0.207, 0.167), Vector2(0.267, 0.222)]   # the centre's distance from the top right, of the height
const TOUCH_CORNERS := [Vector2(0.347, 0.318), Vector2(0.42, 0.35)]   # the same on a touchscreen
## THE COUCH MAP (of the window's height H; W the width). Radii for Normal and Bigger. In a side-by-side split it sits
## between the two halves' hotbar strips, whose inner ends stand at 0.368 W and 0.632 W (B26: a 0.264 W = 0.47 H gap at
## 16:9), as low as the window allows: centre (0.5 W, min(COUCH_SPLIT_Y, 1 - r - COUCH_EDGE) H). On one shared view the
## hotbar is one strip at the bottom centre (its top at about 0.86 H), so the map stands on it: centre
## (0.5 W, (COUCH_SHARED_TOP - r) H).
const COUCH_RADII := [0.095, 0.13]
const COUCH_SPLIT_Y := 0.885
const COUCH_EDGE := 0.015
const COUCH_SHARED_TOP := 0.85
## Each couch player's arrow: the colours of the game's own partner badges (the gold '1', the red '2' over a partner;
## game art, no colour stated in code: matched from the B26 shots).
const PLAYER_COLOURS := [Color(0.93, 0.72, 0.25), Color(0.85, 0.2, 0.15)]
const SAME_MARK := 0.75                           # metres: two players' marks this close are one
const HUD_GAP := 0.012                            # the space kept under a HUD piece the corner map moves below, of the view's height
const TOUCH_HIDDEN := 0.055                       # the radius of the compass a hidden map leaves on a touchscreen, of the height
const NEEDLE_NORTH := Color(0.86, 0.2, 0.15)
const STEPS := 3                                  # the Hidden step's index
const REFRESH := 0.05                             # seconds between asks of the host
const EASE := 10.0

const CREAM := Color(0.9, 0.84, 0.66)
const GOLD := Color(0.8, 0.63, 0.3)
const GOLD_LIT := Color(0.97, 0.86, 0.55)
const GOLD_DARK := Color(0.32, 0.22, 0.09)
const ARROW := Color(0.98, 0.97, 0.94)
const ARROW_EDGE := Color(0.05, 0.04, 0.03)
const OTHER_QUEST := Color(0.25, 0.68, 0.38)
const ENEMY := Color(0.86, 0.14, 0.11)
const DOG := Color(0.62, 0.42, 0.22)
const DAY := Color(0.65, 0.78, 0.84)
const NIGHT := Color(0.09, 0.16, 0.24)
const SUN := Color(0.98, 0.76, 0.2)
const STAR := Color(0.92, 0.95, 1.0)
const DOT_EDGE := Color(0.05, 0.04, 0.03, 0.8)

var host: Object
var canvas: Control
var waited := REFRESH
var wheel_open := [false, false]                  # each player's expression / mods' wheel, as the bus states it
var area := Rect2()                               # where a tap is M (the keyboard player's map), as last told to the host

## Per player (1, 2): their map's state. view is the part of the window their picture fills, in canvas pixels
## (empty: no map for them here); partner the other player's arrow on a shared screen.
var maps := {1: _fresh(), 2: _fresh()}


func _fresh() -> Dictionary:
	return {"step": 0, "state": {}, "texture": null, "north": 0.0, "half_size": 157.5, "centre": Vector2.ZERO,
		"radius": 0.0, "placed": false, "view": Rect2(), "partner": {}, "hud": []}


func _ready() -> void:
	host = Engine.get_singleton("RefiiHost")
	host.input_action.connect(_on_input_action)
	host.expression_wheel.connect(_on_wheel)
	var layer := CanvasLayer.new()
	layer.layer = 6                     # over the UI (5), under the loading screen (8)
	add_child(layer)
	canvas = Control.new()
	canvas.mouse_filter = Control.MOUSE_FILTER_IGNORE
	canvas.set_anchors_preset(Control.PRESET_FULL_RECT)
	canvas.draw.connect(_draw_map)
	layer.add_child(canvas)


func _on_input_action(e: Dictionary) -> void:
	var p := int(e.get("player", 1))
	if not e.get("pressed", false) or e.get("name", "") != "minimap.size" or not maps.has(p):
		return
	# The couch map is player one's state; either player's M steps it.
	var whose := 1 if p == 2 and _couch() else p
	if _in_play(whose):
		maps[whose].step = (maps[whose].step + 1) % (STEPS + 1)


func _on_wheel(e: Dictionary) -> void:
	var p := int(e.get("player", 0))
	if p == 1 or p == 2:
		wheel_open[p - 1] = bool(e.get("open", false))


func _in_play(p: int) -> bool:
	return host.in_play(p) and not host.in_cutscene(p)


## A local player two is in the game (both played here).
func _local_pair() -> bool:
	return host.coop_mode() == 1 and host.player_here(1) and host.player_here(2)


## Two views, one above the other (each the window's full width).
func _stacked() -> bool:
	var view: Rect2 = host.camera_view(1)
	return host.camera_split() and view.size.x >= 0.99 and view.size.y < 0.99


## The couch map: a local pair on one view, through hybrid, or side by side.
func _couch() -> bool:
	return _local_pair() and not _stacked()


## Side by side: two views, each the window's full height.
func _side_by_side() -> bool:
	var view: Rect2 = host.camera_view(1)
	return host.camera_split() and view.size.y >= 0.99 and view.size.x < 0.99


## The part of the window player p's map is placed in, canvas pixels: the window for the couch map (player one's
## state), their drawn view otherwise; empty for no map here.
func _view(p: int) -> Rect2:
	var screen := canvas.get_viewport_rect().size
	if _couch():
		return Rect2(Vector2.ZERO, screen) if p == 1 else Rect2()
	if not host.player_here(p):
		return Rect2()
	var view: Rect2 = host.camera_view(p)
	if not view.has_area():
		return Rect2()
	return Rect2(view.position * screen, view.size * screen)


func _process(delta: float) -> void:
	waited += delta
	var ask := waited >= REFRESH
	if ask:
		waited = 0.0
	for p in [1, 2]:
		var m: Dictionary = maps[p]
		m.view = _view(p)
		if not m.view.has_area():
			m.placed = false
			continue
		if ask:
			m.state = host.minimap(p)
			if m.state.get("texture") != null:
				m.texture = m.state.texture
				m.north = m.state.get("north", 0.0)
				m.half_size = m.state.get("half_size", m.half_size)
			m.partner = host.minimap(2) if p == 1 and _couch() else {}
			m.hud = _hud_rects(p, m.view)
		_place(m, delta)
	_touch_area()
	canvas.queue_redraw()


## Eases player p's frame to where its step puts it in their view; a step away from hiding starts there.
func _place(m: Dictionary, delta: float) -> void:
	if m.step >= STEPS:
		m.placed = false
		return
	var view: Rect2 = m.view
	var scale: float = host.setting("minimap.size", 1.0)
	# A half is sized by its smaller side (a stacked half is wider than tall).
	var wanted_radius: float = SIZES[m.step] * minf(view.size.x, view.size.y) * 0.5 * scale
	var wanted := view.get_center()
	if _couch() and m.step < COUCH_RADII.size():
		var h := view.size.y
		wanted_radius = COUCH_RADII[m.step] * h * scale
		var y: float = minf(COUCH_SPLIT_Y, 1.0 - COUCH_RADII[m.step] - COUCH_EDGE) if _side_by_side() \
			else COUCH_SHARED_TOP - COUCH_RADII[m.step]
		wanted = Vector2(view.position.x + view.size.x * 0.5, view.position.y + y * h)
	elif m.step < CORNERS.size():
		wanted = _corner(m.step, view)
		# Clear of the HUD as it stands in this view (a long hint line along the top reaches the corner).
		var square := Rect2(wanted - Vector2(wanted_radius, wanted_radius), Vector2(wanted_radius, wanted_radius) * 2.0)
		for _pass in m.get("hud", []).size():
			var moved := false
			for rect: Rect2 in m.get("hud", []):
				if rect.intersects(square):
					square.position.y = rect.end.y + HUD_GAP * view.size.y
					moved = true
			if not moved:
				break
		wanted.y = square.position.y + wanted_radius
	var eased := 1.0 - exp(-EASE * delta) if m.placed else 1.0
	m.centre = m.centre.lerp(wanted, eased)
	m.radius = lerpf(m.radius, wanted_radius, eased)
	m.placed = true


## The HUD's pieces drawn now in player p's view (hud_occupied, the window's canvas pixels, as the view is); a backdrop
## (a quarter of the view or more) is left out.
func _hud_rects(p: int, view: Rect2) -> Array[Rect2]:
	var rects: Array[Rect2] = []
	var backdrop := view.get_area() * 0.25
	for piece: Dictionary in host.hud_occupied(p):
		var rect: Rect2 = piece.get("rect", Rect2())
		if rect.has_area() and rect.get_area() < backdrop:
			rects.append(rect)
	return rects


## Where a step's centre stands: the view's top right (by its smaller side), or lower down on a touchscreen.
func _corner(at: int, view: Rect2) -> Vector2:
	var u := minf(view.size.x, view.size.y)
	var corner: Vector2 = TOUCH_CORNERS[at] if host.touch_mode() else CORNERS[at]
	return Vector2(view.end.x - corner.x * u, view.position.y + corner.y * u)


## On a touchscreen (player one's, the keyboard player's), a tap on that player's map (or the ring a hidden one
## leaves) steps its size as M does.
func _touch_area() -> void:
	var wanted := Rect2()
	var m: Dictionary = maps.get(host.keyboard_player(), {})
	if host.touch_mode() and not m.is_empty() and m.texture != null and m.view.has_area() and _in_play(host.keyboard_player()) \
			and host.setting("minimap.show", 1.0) >= 0.5:
		if m.step < STEPS:
			wanted = Rect2(m.centre - Vector2(m.radius, m.radius), Vector2(m.radius, m.radius) * 2.0)
		else:
			var ring: float = TOUCH_HIDDEN * m.view.size.y
			wanted = Rect2(_corner(0, m.view) - Vector2(ring, ring), Vector2(ring, ring) * 2.0)
	if wanted != area:
		area = wanted
		host.touch_area("minimap.size", wanted)


## An element-unit place on player p's map, on the screen; held inside the frame.
func _on_screen(m: Dictionary, place: Vector2) -> Vector2:
	var at: Vector2 = Vector2(place.x, -place.y) * m.radius / m.half_size
	var most: float = m.radius * 0.92
	return m.centre + (at.normalized() * most if at.length() > most else at)


func _draw_map() -> void:
	if host.setting("minimap.show", 1.0) < 0.5:
		return
	# On one shared view the wheel stands at the window's centre, over the couch map's place.
	if _couch() and not _side_by_side() and (wheel_open[0] or wheel_open[1]):
		return
	for p in [1, 2]:
		var m: Dictionary = maps[p]
		if m.texture != null and m.view.has_area() and _in_play(p):
			_draw_one(p, m)


func _draw_one(p: int, m: Dictionary) -> void:
	if m.step >= STEPS:
		if p == host.keyboard_player() and area.has_area():
			_draw_compass(p, area.get_center(), area.size.x * 0.5)
		return
	var centre: Vector2 = m.centre
	var radius: float = m.radius
	var half_size: float = m.half_size
	var unit := radius / 124.0
	var opacity: float = host.setting("minimap.opacity", 0.95)
	var points := PackedVector2Array()
	var uvs := PackedVector2Array()
	for i in 72:
		var edge := Vector2.from_angle(TAU * i / 72.0) * radius
		points.append(centre + edge)
		# The screen's Y runs down and the element's up; the image is turned by north.
		var inside := Vector2(edge.x, -edge.y).rotated(-m.north) * half_size / radius
		uvs.append(Vector2(inside.x, -inside.y) / (2.0 * half_size) + Vector2(0.5, 0.5))
	canvas.draw_colored_polygon(points, Color(1, 1, 1, opacity), uvs, m.texture)
	if m.state.get("proper", false):
		_draw_marks(p, m, unit)
	_draw_rim(centre, radius, unit)
	_draw_clock(centre, radius, unit)


func _draw_marks(p: int, m: Dictionary, unit: float) -> void:
	var couch := _couch()
	# The couch map carries both players' marks, each once: a dog each, enemies near either, by world place.
	var seen: Array[Vector3] = []
	for who in ([1, 2] if couch else [p]):
		var key := "minimap.%d." % who
		if _value(key + "dog") >= 0.5:
			var at := Vector3(_value(key + "dog_x"), _value(key + "dog_y"), _value(key + "dog_z"))
			var dog = host.minimap_point(at.x, at.y, at.z)
			if dog != null:
				_dot(_on_screen(m, dog), 3.5 * unit, DOG)
		for i in range(1, int(_value(key + "n")) + 1):
			var at := Vector3(_value(key + "x%d" % i), _value(key + "y%d" % i), _value(key + "z%d" % i))
			if seen.any(func(other: Vector3) -> bool: return other.distance_to(at) < SAME_MARK):
				continue
			seen.append(at)
			var place = host.minimap_point(at.x, at.y, at.z)
			if place != null:
				_dot(_on_screen(m, place), 4.0 * unit, ENEMY)
	for place in m.state.get("quests", []):
		_dot(_on_screen(m, place), 6.0 * unit, OTHER_QUEST)
	# Alone and online the one arrow is white; on the couch and in a stacked half each is its player's colour and number.
	var numbered := couch or _local_pair()
	if m.partner.has("hero"):
		_draw_arrow(_on_screen(m, m.partner.hero), -m.partner.get("facing", 0.0), unit, PLAYER_COLOURS[1], "2")
	if m.state.has("hero"):
		_draw_arrow(_on_screen(m, m.state.hero), -m.state.get("facing", 0.0), unit,
			PLAYER_COLOURS[p - 1] if numbered else ARROW, str(p) if numbered else "")


func _dot(at: Vector2, size: float, colour: Color) -> void:
	canvas.draw_circle(at, size + 1.0, Color(DOT_EDGE, DOT_EDGE.a * colour.a))
	canvas.draw_circle(at, size, colour)


func _draw_arrow(at: Vector2, turn: float, unit: float, colour: Color, number := "") -> void:
	var shape := [Vector2(0, -10), Vector2(7, 8), Vector2(0, 4), Vector2(-7, 8)]
	var fill := PackedVector2Array()
	var edge := PackedVector2Array()
	for corner: Vector2 in shape:
		fill.append(at + corner.rotated(turn) * unit)
		edge.append(at + (corner * 1.35).rotated(turn) * unit)
	canvas.draw_colored_polygon(edge, ARROW_EDGE)
	canvas.draw_colored_polygon(fill, colour)
	if not number.is_empty():
		# The player's number on the arrow, upright whatever its turn.
		var font := canvas.get_theme_default_font()
		var size := maxi(8, int(9.0 * unit))
		var box := Vector2(size, size)
		canvas.draw_string_outline(font, at + Vector2(-box.x * 0.5, box.y * 0.36), number, HORIZONTAL_ALIGNMENT_CENTER, box.x, size, maxi(2, size / 4), ARROW_EDGE)
		canvas.draw_string(font, at + Vector2(-box.x * 0.5, box.y * 0.36), number, HORIZONTAL_ALIGNMENT_CENTER, box.x, size, ARROW)


func _draw_rim(centre: Vector2, radius: float, unit: float) -> void:
	canvas.draw_arc(centre, radius + 1.5 * unit, 0.0, TAU, 96, GOLD_DARK, 6.0 * unit, true)
	canvas.draw_arc(centre, radius + 1.5 * unit, 0.0, TAU, 96, GOLD, 3.5 * unit, true)
	canvas.draw_arc(centre, radius + 0.5 * unit, PI * 1.05, PI * 1.95, 48, GOLD_LIT, 1.0 * unit, true)


## Hidden on a touchscreen: a small compass in the map's frame, turned with the camera, its red needle and N
## toward north; a tap on it brings the map back.
func _draw_compass(p: int, at: Vector2, ring: float) -> void:
	canvas.draw_circle(at, ring, Color(NIGHT, 0.8))
	canvas.draw_arc(at, ring, 0.0, TAU, 48, GOLD_DARK, ring * 0.2, true)
	canvas.draw_arc(at, ring, 0.0, TAU, 48, GOLD, ring * 0.11, true)
	var north := Vector2.UP.rotated(-_heading(p))
	var side := north.orthogonal()
	for i in 4:
		var tick := north.rotated(PI * 0.5 * i)
		canvas.draw_line(at + tick * ring * 0.68, at + tick * ring * 0.84, Color(GOLD, 0.7), maxf(1.0, ring * 0.05), true)
	canvas.draw_colored_polygon(PackedVector2Array([at + north * ring * 0.62, at + side * ring * 0.16, at - side * ring * 0.16]), NEEDLE_NORTH)
	canvas.draw_colored_polygon(PackedVector2Array([at - north * ring * 0.62, at - side * ring * 0.16, at + side * ring * 0.16]), CREAM)
	canvas.draw_circle(at, ring * 0.08, GOLD_DARK)
	var font := canvas.get_theme_default_font()
	var size := int(ring * 0.36)
	var letter := at + north * ring * 1.0
	var mark: String = host.text("MINIMAP_COMPASS_NORTH")
	canvas.draw_string_outline(font, letter + Vector2(-ring * 0.5, size * 0.36), mark, HORIZONTAL_ALIGNMENT_CENTER, ring, size, maxi(2, size / 5), ARROW_EDGE)
	canvas.draw_string(font, letter + Vector2(-ring * 0.5, size * 0.36), mark, HORIZONTAL_ALIGNMENT_CENTER, ring, size, GOLD_LIT)


## Player p's camera heading on the map, radians clockwise from north (0 when it is not known): their own drawn
## camera (camera_pose, guest axes, never the window's camera) and a point ahead of it, placed by the same
## minimap_point the marks are.
func _heading(p: int) -> float:
	var pose: Dictionary = host.camera_pose(p)
	if pose.is_empty():
		return 0.0
	var forward: Vector3 = pose["forward"]
	forward.z = 0.0                     # guest axes: z is up
	if forward.length() < 0.001:
		return 0.0
	var from: Vector3 = pose["position"]
	var ahead := from + forward.normalized() * 10.0
	var a = host.minimap_point(from.x, from.y, from.z)
	var b = host.minimap_point(ahead.x, ahead.y, ahead.z)
	if a == null or b == null:
		return 0.0
	var d: Vector2 = b - a
	return atan2(d.x, d.y) if d.length() > 0.0001 else 0.0


## The day dial on the rim: day on the left, night on the right, noon's hand over the sun.
func _draw_clock(centre: Vector2, radius: float, unit: float) -> void:
	var size := 26.0 * unit
	var at := centre + Vector2(1, -1).normalized() * (radius + 2.0 * unit)
	canvas.draw_circle(at, size, NIGHT)
	var day := PackedVector2Array()
	for i in 25:
		day.append(at + Vector2.from_angle(PI * 0.5 + PI * i / 24.0) * size)
	canvas.draw_colored_polygon(day, DAY)
	canvas.draw_circle(at + Vector2(-size * 0.5, 0), size * 0.3, SUN)
	for star: Vector2 in [Vector2(0.45, -0.4), Vector2(0.62, 0.15), Vector2(0.3, 0.5)]:
		canvas.draw_circle(at + star * size, 1.4 * unit, STAR)
	var hand := Vector2.from_angle(PI + TAU * (_value("minimap.hour") - 12.0) / 24.0)
	canvas.draw_line(at, at + hand * size * 0.82, ARROW, 2.5 * unit, true)
	canvas.draw_circle(at, 2.5 * unit, ARROW)
	canvas.draw_arc(at, size, 0.0, TAU, 48, GOLD_DARK, 5.0 * unit, true)
	canvas.draw_arc(at, size, 0.0, TAU, 48, GOLD, 3.0 * unit, true)


func _value(key: String) -> float:
	var v: float = host.get_value(key)
	return 0.0 if is_nan(v) else v
