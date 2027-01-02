-- Put the Chair Down: a villager who is not at a table lets go of the chair after a load.
--
-- A villager holds the chair in the left hand while sitting down and standing up, and the seated
-- behaviours' FastExit (ai/behaviours/behaviourhomeseated.lua, behaviourbarbase.lua) takes it out of
-- the hand and puts it back at the table. The hand is stored with the level, but when the behaviour is
-- not running after the load, no FastExit follows and the villager carries the chair around for good.
-- This does FastExit's part for exactly those villagers, with the same calls.

local function leaves_it_to_the_game(villager)
	if ModeManager.IsAvailable(villager) and ModeManager.HasMode(villager, EEntityModeType.EM_SITTING) then
		return true
	end
	local behaviour = AIManager:GetCurrentBehaviourInstance(villager)
	return behaviour ~= nil and (behaviour.CleanupAnimations ~= nil
		or AIManager:IsModeMaintained(behaviour.MaintainedModes, AIManager.Modes.SITTING))
end

-- The table's seat this chair belongs to, or 0. The game hands out a free seat of the table at random and
-- has no call that lists them, so this asks until the chair's own comes up. Only ids the game returned may
-- be passed back in: the location calls crash on any other.
local SEAT_DRAWS = 64

local function seat_of_chair(building, table_entity, chair)
	for _ = 1, SEAT_DRAWS do
		local seat = ManagedLocations.GetUnoccupiedLocationOnObject(building, ELocationType.ELS_SIT, table_entity)
		if seat == 0 then
			return 0
		end
		if ManagedLocations.GetAttachedEntityAssociatedWithLocation(building, seat) == chair then
			return seat
		end
	end
	return 0
end

-- The place a chair stands at when nobody sits on it, or nil for anything that is not a table's chair.
local function place_at_table(chair)
	if not OwnedEntity.IsAvailable(chair) then
		return nil
	end
	local table_entity = OwnedEntity.GetOwner(chair)
	if table_entity == nil or not table_entity:IsAlive() then
		return nil
	end
	local building = OwnedEntity.IsAvailable(table_entity) and OwnedEntity.GetOwner(table_entity) or nil
	if building == nil or not building:IsAlive() or not ManagedLocations.IsAvailable(building) then
		return nil
	end
	local seat = seat_of_chair(building, table_entity, chair)
	if seat == 0 then
		return nil
	end
	local place = ManagedLocations.GetCorrespondingLocation(building, seat, ELocationType.ELS_CHAIR_IN)
	return ManagedLocations.GetPositionForLocation(building, place)
end

Refii.on("level_loaded", function()
	for _, entry in pairs(AIManager.Entities) do
		local villager = entry.Entity
		if villager and villager:IsAlive() and Carrying.IsAvailable(villager) and not leaves_it_to_the_game(villager) then
			local held = Carrying.GetEntityInSlot(villager, DummyObjects.HAND_LEFT)
			local place = held and held:IsAlive() and place_at_table(held)
			if place then
				Carrying.RemoveEntityFromSlot(villager, DummyObjects.HAND_LEFT)
				held:SetPosition(place)
				PhysicsFilterManager.ClearFilterObjects(villager, EFilterObjectSource.FILTER_FROM_AI)
				PhysicsCharacter.SetAsPushableByHero(villager, true)
				Refii.log("put a chair back at its table")
			end
		end
	end
end)
