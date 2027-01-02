namespace Refii.Tests;

using GdUnit4;
using static GdUnit4.Assertions;
using Refii.Titles.Fable2;

/// <summary>
/// A villager still leaving a scene when the hero sleeps. The shipped sleep fix-up clears its current
/// behaviour and keeps the scene one it is leaving; the AI update indexes the current behaviour while it
/// handles an exit, threw at that villager every tick, and every NPC after it stood still. The core Lua is
/// run whole, over stand-ins for the AI manager that keep what the shipped one reads and writes.
/// </summary>
[TestSuite]
public class SleepDuringSceneExitTests
{
	private const string Game = """
		do
			local cutscene = "BehaviourCutscenePerformAction"
			ActiveGroup, Exits, Ticked, Next = {}, {}, {}, {}
			Brain = { SetCurrentlyActiveBehaviourGroupIndex = function(entity, index) ActiveGroup[entity] = index end }
			AIManager = { Entities = {} }

			-- What the shipped fix-up leaves behind: a scene behaviour is neither ended nor cleared.
			function AIManager:DoSleepFixUp()
				for _, entry in pairs(self.Entities) do
					local groups = entry.BehaviourGroups
					if groups.ExitingBehaviour and groups.ExitingBehaviour.Name ~= cutscene then
						groups.ExitingBehaviour, groups.CurrentBehaviourGroup = nil, nil
						groups.CurrentBehaviourHasFinished = true
					end
					if groups.CurrentBehaviour and groups.CurrentBehaviour.Name ~= cutscene then
						groups.CurrentBehaviour, groups.CurrentBehaviourGroup = nil, nil
						groups.CurrentBehaviourHasFinished = true
					end
				end
			end

			-- One exit step of an instance; three of them and it has left.
			local function exit(instance)
				instance.steps = (instance.steps or 0) + 1
				Exits[instance.name] = instance.steps
				return instance.steps >= 3
			end

			-- One AI tick, with the reads of the current behaviour the shipped loop makes during an exit.
			function Tick()
				for id = 1, table.maxn(AIManager.Entities) do
					local groups = AIManager.Entities[id].BehaviourGroups
					local new = groups.CurrentBehaviourHasFinished and Next[id]
					if new then
						if groups.ExitingBehaviour then
							groups.CurrentBehaviour.BehaviourInstance.ended = true
						elseif groups.CurrentBehaviour then
							local old = groups.CurrentBehaviour
							if not exit(old.OldBehaviourInstance or old.BehaviourInstance) then
								groups.ExitingBehaviour = old
							end
						end
						groups.CurrentBehaviour, groups.CurrentBehaviourHasFinished = new, false
					end
					if groups.ExitingBehaviour then
						local leaving = groups.ExitingBehaviour
						if exit(leaving.OldBehaviourInstance or leaving.BehaviourInstance) then
							groups.ExitingBehaviour = nil
							groups.CurrentBehaviour.OldBehaviourInstance = nil
						end
					elseif groups.CurrentBehaviour and not groups.CurrentBehaviourHasFinished then
						Ticked[id] = groups.CurrentBehaviour.Name
					end
				end
			end

			function Villager(id)
				local scene = { Name = cutscene, BehaviourInstance = { name = "scene" .. id } }
				local walk = { Name = "Walk", BehaviourInstance = { name = "walk" .. id } }
				local groups = { { walk, Name = "Everyday" }, { scene, Name = "Cutscene" } }
				groups.CurrentBehaviour, groups.CurrentBehaviourGroup = walk, groups[1]
				groups.CurrentBehaviourHasFinished = false
				AIManager.Entities[id] = { Entity = "entity" .. id, BehaviourGroups = groups }
				Next[id] = walk
				return groups, scene, walk
			end
		end

		""";

	[TestCase]
	public void EveryNpcIsStillUpdatedAndTheSceneIsLeftOnce()
	{
		Run("""

			local speaker, scene, walk = Villager(1)
			local bystander = Villager(2)
			speaker.ExitingBehaviour = scene
			Tick()
			AIManager:DoSleepFixUp()
			for _ = 1, 6 do
				Tick()
			end
			assert(Ticked[2] == "Walk", "the villager after the speaker is not updated")
			assert(Ticked[1] == "Walk", "the speaker never takes up its next behaviour")
			assert(speaker.ExitingBehaviour == nil, "the speaker never leaves the scene")
			assert(Exits.scene1 == 3, "the exit took " .. tostring(Exits.scene1) .. " steps, not the 3 it has")
			""");
	}

	[TestCase]
	public void AnExitThatEndsBeforeTheNextBehaviourIsPickedStopsNobody()
	{
		Run("""

			local speaker, scene, walk = Villager(1)
			Villager(2)
			speaker.ExitingBehaviour = scene
			AIManager:DoSleepFixUp()
			Next[1] = nil
			for _ = 1, 6 do
				Tick()
			end
			assert(Ticked[2] == "Walk", "the villager after the speaker is not updated")
			assert(speaker.CurrentBehaviour == scene and speaker.CurrentBehaviourHasFinished, "not a finished scene behaviour")
			assert(speaker.CurrentBehaviourGroup == speaker[2] and ActiveGroup.entity1 == 2, "not the scene's group")
			""");
	}

	[TestCase]
	public void TheInstanceStillLeavingIsTheOneKept()
	{
		Run("""

			local speaker, scene = Villager(1)
			local leaving = scene.BehaviourInstance
			scene.OldBehaviourInstance = leaving
			scene.BehaviourInstance = { name = "newer" }
			speaker.ExitingBehaviour = scene
			AIManager:DoSleepFixUp()
			assert(scene.BehaviourInstance == leaving and scene.OldBehaviourInstance == nil)
			for _ = 1, 6 do
				Tick()
			end
			assert(Exits.scene1 == 3 and Exits.newer == nil, "the newer, ended instance was exited")
			""");
	}

	private static void Run(string test)
	{
		bool passed = LuaRun.Passes(Game + CoopHeroLua.InitText + test, "=core_init", out string error);
		AssertThat(passed).OverrideFailureMessage("the script failed: " + error).IsTrue();
	}
}
