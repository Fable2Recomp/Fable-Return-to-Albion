-- Souls Combat: the toggled lock-on.
--
-- A module of init.lua (require("lockon")).

local S = SoulsCombat
local C = require("common")
local Setting, IsPlayer = C.Setting, C.IsPlayer

----------------------------------------------------------------------------------------------------
-- LOCK-ON: LT toggles the lock instead of being held.
--
-- THE LOCK IS OURS: one state per hero, flipped by the LT PRESS itself, and the game's lock is set
-- to match it through Refii.lock_target / release_lock (the targeting component's force byte and
-- the player's look-at flag, what a held LT states). Keying off the game's own look-at flag stuck
-- locked: it is set only by a camera event on LT down, not delivered again while the lock holds.
--
--   game_action — LT is ACTION_LOCK_SET on press and ACTION_LOCK_RELEASE on release. The
--     receiver has no case for the set, and its case for the release already skips the lock
--     removal while the force byte is set (0x826e5db4): neither is cancelled; the press flips our
--     lock.
--   look_at_button — every write of the player's look-at flag (the camera's press event, and the
--     API's own lock and release) arrives with `down` writable, so the flag always equals our
--     lock, whoever asks.
--   lock_lost — THE LOCK ENDS WHEN THERE IS NOTHING TO LOCK. The game never clears the force
--     byte: when it drops its TARGET_LOCK mode (the target died or left reach) the targeting update
--     re-selects within 8 ticks while the byte holds, and with none found leaves the camera locked
--     on nothing. So a drop, and a toggle that finds nothing, gives the lock lock_drop_seconds
--     (Refii.after) to hold a valid target — the one Refii.locked_target reports, living
--     (Refii.living: in the world and, for a creature, not killed — the selector's own test) —
--     and releases it otherwise.
--   Refii.wheel_switches_target(hero, true) — while the lock holds, on the keyboard and mouse the
--     wheel switches target (up the next left, down the next right) and moving the mouse never
--     does; a pad's right-stick flick is untouched. The statement is sticky: the engine restates
--     it every tick until it is turned off or the player holds no target, so it is made again
--     whenever the lock's target changes (target_changed) and turned off when the lock is.
--   hero_gone — a hero that stopped existing (a level change, a partner leaving) holds no lock.
--   A RELEASE THAT IS NOT OURS ENDS OUR LOCK. Refii.release_lock(p) from another mod or the game's Lua clears
--     the force byte and writes the look-at flag down. Nothing else writes it down while our lock holds: our own
--     release clears S.Locked first, and the game's LT release (CPlayerActionReceiver_ProcessAction case 0x32)
--     skips its write while the force byte is set — `lbz r11,0x14(r31)` / `bne loc_826E5E20` 0x826e5db4..0x826e5dbc,
--     `mr r30,r26` (r26 = 0) / `beq loc_826E5FCC` 0x826e5e20..0x826e5e2c, past `li r4,0; bl
--     CPlayer_SetLookAtButtonDown` 0x826e5fc0..0x826e5fc8. So a write down while locked is a release: the lock
--     ends and the write stands.
--
-- IN A CUTSCENE LT IS THE GAME'S. A full cutscene, a foreground interactive cutscene, or a camera
-- the game gave held LT (a conversation's talking camera on the speaker, a quest's look-at) is
-- what Refii.in_cutscene states for that hero; while it holds, held LT frames what the game chose.
-- So for that hero: the press toggles nothing, the look-at flag passes through as the game writes
-- it, and the cutscene event's rising edge releases any lock, leaving the camera to the game. The
-- lock stays released afterwards; LT toggles again once the cutscene has ended.
----------------------------------------------------------------------------------------------------

-- The heroes currently locked, by handle.
S.Locked = {}

local function IsLocked(hero)
	return hero ~= nil and S.Locked[hero] ~= nil
end

-- Whether the game holds this hero's LT for a cutscene: nil and 0 heroes are never in one.
local function InCutscene(hero)
	local p = hero ~= nil and Refii.player_of(hero) or 0
	return IsPlayer(p) and Refii.in_cutscene(p) == true
end

-- The game's own test for "a target worth locking": held by the lock, in the world, not killed.
local function HasValidTarget(p)
	local target = Refii.locked_target(p)
	return target ~= nil and Refii.living(target)
end

local function DropKey(hero)
	return "souls_combat.lock_drop." .. hero
end

-- Puts the game's lock where ours says, through the API: the force byte and the look-at flag,
-- and the wheel's statement with them.
local function ApplyLock(hero, on)
	local p = Refii.player_of(hero)
	if not IsPlayer(p) then
		return
	end
	if on then
		Refii.lock_target(p)  -- the game's own pick
	else
		Refii.release_lock(p)
	end
	Refii.wheel_switches_target(hero, on)
end

local function Unlock(hero, why)
	S.Locked[hero] = nil
	Refii.cancel(DropKey(hero))
	ApplyLock(hero, false)
	Refii.log("Souls Combat: lock-on OFF (" .. why .. ")")
end

-- lock_drop_seconds from now, the lock ends unless it holds a valid target.
local function ReleaseIfNothingToLock(hero)
	Refii.after(Setting("lock_drop_seconds", 0.5), function()
		if not IsLocked(hero) then
			return
		end
		local p = Refii.player_of(hero)
		if not IsPlayer(p) then
			S.Locked[hero] = nil
		elseif not HasValidTarget(p) then
			Unlock(hero, "no target")
		end
	end, DropKey(hero))
end

Refii.on("game_action", function(e)
	if e.action ~= Refii.ACTION_LOCK_SET then
		return
	end
	if InCutscene(e.hero) then
		local _, kinds = Refii.in_cutscene(Refii.player_of(e.hero))
		Refii.log("Souls Combat: LT for player " .. tostring(Refii.player_of(e.hero)) ..
			" left to the game: it holds LT for a cutscene (kinds " .. tostring(kinds) .. ")")
		return
	end
	if IsLocked(e.hero) then
		Unlock(e.hero, "toggle")
		return
	end
	S.Locked[e.hero] = true
	ApplyLock(e.hero, true)
	ReleaseIfNothingToLock(e.hero)
	Refii.log("Souls Combat: lock-on ON")
	-- The release ends nothing while locked: the game's own case honours the force byte, and the
	-- look-at flag is held by the handler below.
end)

Refii.on("lock_lost", function(e)
	if Refii.event_replica() or not IsLocked(e.hero) then
		return
	end
	ReleaseIfNothingToLock(e.hero)
end)

Refii.on("target_changed", function(e)
	if e.target ~= 0 and IsLocked(e.hero) and not Refii.event_replica() then
		Refii.wheel_switches_target(e.hero, true)
	end
end)

Refii.on("hero_gone", function(e)
	if IsLocked(e.hero) then
		S.Locked[e.hero] = nil
		Refii.cancel(DropKey(e.hero))
	end
end)

-- The flag is the lock against the game's own writes — the camera's press event writes it up, and while the lock holds
-- nothing of the game's writes it down (the force byte stops the LT release's write). A write down while locked is
-- Refii.release_lock by another: the lock ends and the write stands. In a cutscene the flag is the game's: a held
-- LT looks where the game chose.
Refii.on("look_at_button", function(e)
	if InCutscene(e.hero) then
		return
	end
	if IsLocked(e.hero) and not e.down then
		S.Locked[e.hero] = nil
		Refii.cancel(DropKey(e.hero))
		Refii.wheel_switches_target(e.hero, false)
		Refii.log("Souls Combat: lock-on OFF (released by release_lock)")
		return
	end
	e.down = IsLocked(e.hero)
end)

-- ASKING FOR THE WHEEL ENDS THE LOCK. The game refuses the expression wheel while a look-at or target lock holds
-- (CanPlayerOpenQuickMenu: the look-at flag with a target, TARGET_LOCK on top), so under our sticky lock Back did
-- nothing. The player asked for the wheel: the refusal (wheel_refused, reason 1) ends that player's lock and asks the
-- core to ask the game again, which opens the wheel once the game has dropped its lock mode.
Refii.on("wheel_refused", function(e)
	if e.reason ~= 1 or not IsPlayer(e.player) then
		return
	end
	local hero = Refii.player_hero(e.player)
	if not IsLocked(hero) then
		return
	end
	Unlock(hero, "the wheel was asked for")
	e.ask_again = true
end)

-- A cutscene starting ends the lock of the hero it holds (player 0, a full cutscene: both heroes),
-- so the camera is the game's for the whole scene.
Refii.on("cutscene", function(e)
	if not e.active then
		return
	end
	for hero in pairs(S.Locked) do
		if e.player == 0 or Refii.player_of(hero) == e.player then
			Unlock(hero, "cutscene")
		end
	end
end)
