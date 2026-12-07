-- Minimap: what godot/minimap.gd needs that only the guest's Lua can answer.
--
-- The map itself, the hero and the other quests come from the host (RefiiHost.minimap). This
-- publishes the clock and, for EACH player this machine plays (Refii.player_here: both on the couch,
-- one on each machine online), around that player's hero their dog and the enemies near — each
-- player's own keys, so each drawn view's map shows its own:
--   minimap.hour                 the game clock, 0..24
--   minimap.<p>.dog              1 when player p's dog's place is published, else 0
--   minimap.<p>.dog_x, _y, _z    its world position
--   minimap.<p>.n                how many enemies are listed near player p's hero
--   minimap.<p>.x<i>, y<i>, z<i> each one's world position

local MAX = 24
local EVERY = 0.25   -- seconds between looks

local published = {}
local waited = 0

local function publish(key, value)
	if published[key] ~= value then
		published[key] = value
		Refii.publish(key, value)
	end
end

local function scan_dog(p)
	local dog = Refii.player_dog(p)
	local x, y, z
	if dog ~= nil then
		x, y, z = Refii.position(dog)
	end
	local key = "minimap." .. p .. "."
	if x == nil then
		publish(key .. "dog", 0)
		return
	end
	publish(key .. "dog_x", x)
	publish(key .. "dog_y", y)
	publish(key .. "dog_z", z)
	publish(key .. "dog", 1)
end

local function scan_player(p)
	local key = "minimap." .. p .. "."
	scan_dog(p)
	local n = 0
	local hero = Refii.player_hero(p)
	if hero ~= nil and Refii.setting("minimap.enemies", 1) >= 0.5 and Refii.living(hero) then
		local x, y, z = Refii.position(hero)
		for _, e in ipairs(x and Refii.near(x, y, z, Refii.setting("minimap.range", 50), true) or {}) do
			if n >= MAX then
				break
			end
			if Refii.player_of(e) == 0 and Refii.relation(hero, e) == 4 and Refii.living(e) then
				local ex, ey, ez = Refii.position(e)
				if ex ~= nil then
					n = n + 1
					publish(key .. "x" .. n, ex)
					publish(key .. "y" .. n, ey)
					publish(key .. "z" .. n, ez)
				end
			end
		end
	end
	publish(key .. "n", n)
end

local function scan()
	publish("minimap.hour", Refii.time_of_day())
	for p = 1, 2 do
		if Refii.player_here(p) then
			scan_player(p)
		else
			publish("minimap." .. p .. ".n", 0)
			publish("minimap." .. p .. ".dog", 0)
		end
	end
end

Refii.on("tick", function(e)
	waited = waited + e.seconds
	if waited >= EVERY then
		waited = 0
		scan()
	end
end)

Refii.on("level_unloading", function()
	for p = 1, 2 do
		publish("minimap." .. p .. ".n", 0)
		publish("minimap." .. p .. ".dog", 0)
	end
end)
