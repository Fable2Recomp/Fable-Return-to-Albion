-- Souls Combat: each player's three bars always on screen while that player is in play.
--
-- A module of init.lua (require("bars")).

local S = SoulsCombat
local C = require("common")
local Setting, IsPlayer = C.Setting, C.IsPlayer

----------------------------------------------------------------------------------------------------
-- THE BARS: while a player is in play, that player's health readout — and with it the mana and
-- stamina copies (ui/hud.json), which follow its state — is held on screen, full or not; out of
-- play the game's own show and fade decide, as for the rest of the HUD.
--   Refii.hud_hold — the piece is the player's own readout in hud.bgf (PlayerHealth for player
--     one, CoopHealth for player two), held on both players' HUDs (player 0): each view folds its
--     own player's holds and draws the piece of the player it shows (player two's half and a
--     joiner's window draw the keyed CoopHealth), so a shared screen, either half of a split screen
--     and either machine of an online session show the right one. The hold draws the readout over
--     the guest's timed fade on its Health element. CoopHealth is held only while a player two
--     stands (a solo window still admits the partner readout). A henchman player two is a player
--     two: the mod keeps its pools (stamina.lua, mana.lua: players 1 and 2, whatever the body), so
--     its three bars show as a hero's do.
--   Holds clear when the chunk reloads and when the game goes down: this chunk states them as it
--     loads, and again on each hero_ready.
--   In play: the player's hero stands (hero_ready / hero_gone), no full or interactive cutscene
--     holds for them (Refii.in_cutscene, the cutscene event), the game's pause is not in force
--     (paused: the pause book and every screen entered from play, a level change) and its menu
--     mode is off (menu_opened / menu_closed). A full cutscene also takes the whole HUD down.
--   setting_changed — bars_always_when_not_full turned on or off (0: the game's own show and fade).
----------------------------------------------------------------------------------------------------

local kPieces = { "PlayerHealth", "CoopHealth" }
local kCutsceneHides = Refii.CUTSCENE_FULL + Refii.CUTSCENE_INTERACTIVE

-- Whether each player's readout is held now. Fresh with the chunk: a Lua reload clears every hold.
S.BarsHeld = { false, false }
-- The game's pause and menu mode, as their events last stated them (a reload mid-pause starts out of it).
S.BarsPaused = false
S.BarsMenu = false

-- Whether player p is in play with a HUD.
local function InPlay(p)
	if S.BarsPaused or S.BarsMenu or Refii.player_hero(p) == nil then
		return false
	end
	return not Refii.in_cutscene(p, kCutsceneHides)
end

local function Hold(p, on, restate)
	if S.BarsHeld[p] ~= on or restate then
		S.BarsHeld[p] = on
		Refii.hud_hold(0, kPieces[p], on)
	end
end

local function Recheck(p, restate)
	Hold(p, Setting("bars_always_when_not_full", 1) ~= 0 and InPlay(p), restate)
end

local function RecheckAll()
	for p = 1, 2 do
		Recheck(p)
	end
end

RecheckAll()

Refii.on("hero_ready", function(e)
	if IsPlayer(e.player) then
		Recheck(e.player, true)
	end
end)

Refii.on("hero_gone", function(e)
	if IsPlayer(e.player) then
		Hold(e.player, false)
	end
end)

-- Player 0 is a full cutscene, every player's.
Refii.on("cutscene", function(e)
	if IsPlayer(e.player) then
		Recheck(e.player)
	else
		RecheckAll()
	end
end)

Refii.on("paused", function(e)
	S.BarsPaused = e.paused and true or false
	RecheckAll()
end)

Refii.on("menu_opened", function()
	S.BarsMenu = true
	RecheckAll()
end)

Refii.on("menu_closed", function()
	S.BarsMenu = false
	RecheckAll()
end)

Refii.on("setting_changed", function(e)
	if e.key == "souls_combat.bars_always_when_not_full" then
		RecheckAll()
	end
end)
