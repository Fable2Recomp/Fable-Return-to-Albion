using System;
using System.Linq;
using System.Text;
using Godot;
using Refii.Bnk;
using Refii.Core;
using Refii.Gdb;
using Refii.Mods;
using Refii.Models;
using Refii.Save;

namespace Refii.Titles.Fable2;

using Refii.Hero;

public static class Engine_MorphMirrorRuntime
{
    public const string EntityName = "RefiiMorphMirror";
    public const string ActionName = "OnActionUseRefiiMorphMirror";
    public const string ActiveKey = "refii.morph_mirror.active";
    public const string RotationKey = "refii.morph_mirror.rotation";
    /// <summary>The guest player (1 or 2) whose hero is at the Mirror, stated when it is used.</summary>
    public const string PlayerKey = "refii.morph_mirror.player";
    public const string DogRotationKey = "refii.morph_mirror.dog_rotation";
    public const string DogBreedKey = "refii.morph_mirror.dog_breed";
    public const int NoDog = -2;
    public const float DogOffset = 1.6f;
    public const string DogPlaceKey = "refii.morph_mirror.dog_place";
    public const string ModelPath = "art/refii/morph_mirror/refii_morph_mirror.mdl";
    public const string TargetMarker = "Prop.Focal.CharacterLookat";
    public const string QuestSpotName = "RefiiMorphMirrorSpot";
    public const float InteractionDistance = 4f;
    public const float TargetRadius = 1.2f;
    public static readonly uint Record = Engine_GameHash.Fnv1(EntityName);

    public static string BuildScript(Engine_MorphMirrorPlacement placement, bool quest = true)
    {
        if (!placement.Enabled) return string.Empty;
        if (!placement.Pose.IsFinite() || !placement.HeroPose.IsFinite())
            throw new InvalidOperationException("The MorphMirror placement is invalid.");
        string level = placement.LevelPath.Length > 0 ? placement.LevelPath : placement.LevelName;
        return ScriptFor(level, Vector(placement.Pose.Origin), Vector(placement.HeroPose.Origin),
            Vector(-placement.HeroPose.Basis.Z.Normalized()), Vector(-placement.Pose.Basis.Z.Normalized()),
            placement.Pose.Basis.Scale.Abs().Y, quest);
    }

    private static string Vector(Vector3 v) => FormattableString.Invariant($"CVector3({v.X:R},{v.Z:R},{v.Y:R})");

    public static string ScriptFor(string level, string position, string stand, string facing,
        string mirrorFacing = "CVector3(0,1,0)", float mirrorScale = 1f, bool quest = true, bool dog = true)
    {
        level = level.Replace('/', '\\');
        if (level.Split('\\').Any(part => part.Length == 0 || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
            throw new InvalidOperationException("The MorphMirror level path is invalid.");
        level = level.Replace("\\", "\\\\");
        if (!float.IsFinite(mirrorScale) || mirrorScale <= 0)
            throw new InvalidOperationException("The MorphMirror scale is invalid.");
        string scale = FormattableString.Invariant($"{mirrorScale:R}");
        string questOn = quest ? "true" : "false";
        string dogOn = dog ? "true" : "false";
        string dogOffset = FormattableString.Invariant($"{DogOffset:R}");
        string breeds = string.Join(", ", Engine_MorphMirrorDogSettings.Breeds.Select(breed => "\"" + breed + "\""));
        const string questName = Engine_MorphMirrorQuest.QuestName;
        const string questDefinition = Engine_MorphMirrorQuest.DefinitionName;
        const string questObjective = Engine_MorphMirrorQuest.ObjectiveTag;
        const int questGold = Engine_MorphMirrorQuest.RewardGold;
        const int questMargin = Engine_MorphMirrorQuest.TrailMargin;
        return $$"""
        if not RefiiMorphMirror then
            RefiiMorphMirror = {}
            local mirror
            local hero
            local originalPosition
            local originalFacing
            local idleAction
            local defaultFacing = {{facing}}
            local previewFacing = defaultFacing
            local rotation = 0
            local touched = 0
            local frame = -1
            local retry = 0
            local entered = false
            local active = false
            local questOn = {{questOn}}
            local dogOn = {{dogOn}}
            local heroPlayer = 1
            local dog
            local dogHandle
            local dogIdle
            local dogRotation = 0
            local dogFacing = defaultFacing
            local dogFailed = false
            local dogBreeds = { {{breeds}} }
            local dogStand
            local dogPlace
            local function placeDog(offset)
                dogPlace = offset
                local fx, fy = defaultFacing:GetX(), defaultFacing:GetY()
                local length = math.sqrt(fx * fx + fy * fy)
                if length > 0.0001 then
                    local at = {{stand}}
                    dogStand = CVector3(at:GetX() - fy / length * offset, at:GetY() + fx / length * offset, at:GetZ())
                end
            end
            placeDog({{dogOffset}})
            local questFailed = false
            local questUsed = false
            local questMarked
            local questPoint
            local questReport
            local questTidy = false
            local questCheck = 0
            Refii.publish("{{ActiveKey}}", 0)
            local function dogOf(player)
                local handle = Refii.player_dog and Refii.player_dog(player) or nil
                if type(handle) ~= "number" or handle == 0 then return nil, nil end
                local found = Refii.entity(handle)
                if found and found:IsAlive() then return found, handle end
                return nil, nil
            end
            local function dogBreed(d)
                local record = d and d:GetRecord()
                if not record or record:IsNull() then return -1 end
                local id = record:GetID()
                for index, name in ipairs(dogBreeds) do
                    local breed = GDB.GetRecord(name)
                    if breed and not breed:IsNull() and breed:GetID() == id then return index - 1 end
                end
                return -1
            end
            local function dogRelease()
                if dog and dog:IsAlive() then
                    if dogIdle and Action.IsActionPluggedIn(dog, dogIdle) then Action.FinishAllActions(dog) end
                    if AIManager and AIManager.ResetMustStay then AIManager:ResetMustStay(dog) end
                end
                dog = nil
                dogHandle = nil
                dogIdle = nil
            end
            local function dogHold()
                if not dogOn then return end
                local place = Refii.value("{{DogPlaceKey}}")
                if type(place) == "number" and place == place and math.abs(place) >= 0.5 and math.abs(place) <= 3 and place ~= dogPlace then
                    placeDog(place)
                    if dog and dog:IsAlive() and Physics.TeleportToPosition then Physics.TeleportToPosition(dog, dogStand) end
                end
                if not dogStand then return end
                local now, handle = dogOf(heroPlayer)
                if handle ~= dogHandle or (dog and not dog:IsAlive()) then
                    dogRelease()
                    dog = now
                    dogHandle = handle
                    if dog then
                        if Physics.TeleportToPosition then Physics.TeleportToPosition(dog, dogStand) else dog:SetPosition(dogStand) end
                        Physics.SetFacingVector(dog, dogFacing)
                        if AIManager and AIManager.SetMustStay and EDogStayType then
                            AIManager:SetMustStay(dog, EDogStayType.DOG_STAY_TYPE_STAND)
                        end
                    end
                    Refii.publish("{{DogBreedKey}}", dog and dogBreed(dog) or {{NoDog}})
                end
                if not dog then return end
                local yaw = Refii.value("{{DogRotationKey}}") or 0
                if type(yaw) ~= "number" or yaw ~= yaw or yaw == math.huge or yaw == -math.huge then yaw = 0 end
                if yaw ~= dogRotation then
                    dogRotation = yaw
                    local c, s = math.cos(yaw), math.sin(yaw)
                    local x, y = defaultFacing:GetX(), defaultFacing:GetY()
                    dogFacing = CVector3(x * c - y * s, x * s + y * c, 0)
                end
                if not (dogIdle and Action.IsActionPluggedIn(dog, dogIdle)) then
                    dogIdle = Action.SetCurrentAction(dog, {
                        Type = EScriptableAction.LOOP,
                        Priority = EActionPriority.PRIORITY_INTERACTION,
                        CanBeOverridenBySamePriority = false,
                        OverrideLooking = true,
                        LoopAction = { Type = EScriptableAction.DOG_ANIMATION, Anim = "StandIdle", HasMovement = false, OverrideLooking = true },
                        NumLoops = 0
                    })
                end
                dog:SetPosition(dogStand)
                Physics.SetFacingVector(dog, dogFacing)
            end
            local function dogStep(what, ...)
                if dogFailed then return end
                local ok, err = pcall(what, ...)
                if not ok then
                    dogFailed = true
                    pcall(dogRelease)
                    print("[refii-morph-mirror] dog: " .. tostring(err))
                end
            end
            function RefiiMorphMirror.SetBreed(index)
                dogStep(function()
                    local old, oldHandle = dog, dogHandle
                    if not old then old, oldHandle = dogOf(heroPlayer) end
                    if not old or not old:IsAlive() then return end
                    local name = dogBreeds[(index or -1) + 1]
                    if not name or dogBreed(old) == index then return end
                    local record = GDB.GetRecord(name)
                    if not record or record:IsNull() or not OnCarriedActionUseBase or not OnCarriedActionUseBase.ApplyDogChange then return end
                    local owner = Refii.player_hero and Refii.player_hero(heroPlayer)
                    owner = owner and Refii.entity(owner) or hero
                    dogRelease()
                    local combat = Refii._dog_combat and oldHandle and Refii._dog_combat(oldHandle) or nil
                    local raiseCombat = Dog and Dog.RaiseCombatLevelTo
                    if raiseCombat then Dog.RaiseCombatLevelTo = function() end end
                    local function change() OnCarriedActionUseBase:ApplyDogChange(old, record) end
                    if Refii._dog_restoring then Refii._dog_restoring(true) end
                    local ok, err = pcall(function()
                        if RefiiCoop and RefiiCoop.WithDogOf and owner then RefiiCoop.WithDogOf(owner, change) else change() end
                    end)
                    if raiseCombat then Dog.RaiseCombatLevelTo = raiseCombat end
                    local _, newHandle = dogOf(heroPlayer)
                    if ok and combat and newHandle and raiseCombat then raiseCombat(Refii.entity(newHandle), combat) end
                    if Refii._dog_restoring then Refii._dog_restoring(false) end
                    if not ok then error(err, 0) end
                    if active then dogHold() end
                end)
            end
            function RefiiMorphMirror.End()
                dogStep(dogRelease)
                dogRotation = 0
                dogFacing = defaultFacing
                Refii.publish("{{DogRotationKey}}", 0)
                Refii.publish("{{DogBreedKey}}", {{NoDog}})
                if hero and hero:IsAlive() then
                    if idleAction and Action.IsActionPluggedIn(hero, idleAction) then Action.FinishAllActions(hero) end
                    if IsLevelLoaded("{{level}}") then
                        if originalPosition then hero:SetPosition(originalPosition) end
                        if originalFacing then Physics.SetFacingVector(hero, originalFacing) end
                    end
                end
                hero = nil
                originalPosition = nil
                originalFacing = nil
                idleAction = nil
                active = false
                Refii.publish("{{RotationKey}}", 0)
                Refii.publish("{{ActiveKey}}", 0)
            end
            function RefiiMorphMirror.Touch()
                touched = Timing.GetWorldFrame()
            end
            function RefiiMorphMirror.HoldIdle()
                if idleAction and Action.IsActionPluggedIn(hero, idleAction) then return true end
                idleAction = Action.SetCurrentAction(hero, {
                    Type = EScriptableAction.LOOP,
                    Priority = EActionPriority.PRIORITY_INTERACTION,
                    CanBeOverridenBySamePriority = false,
                    OverrideLooking = true,
                    LoopAction = { Type = EScriptableAction.PLAY_ANIMATION, Anim = "Idle", HasMovement = false, OverrideLooking = true },
                    NumLoops = 0
                })
                return idleAction and Action.IsActionPluggedIn(hero, idleAction)
            end
            OnActionUseRefiiMorphMirror = OnActionUseBase:new()
            function OnActionUseRefiiMorphMirror:Update()
                if active or not self.ItemBeingUsed:IsAlive() or self.ItemBeingUsed:GetName() ~= "{{EntityName}}"
                    or not self.EntityUsingItem or not IsLevelLoaded("{{level}}") then return end
                -- A plain henchman has no look of their own: the use the game hands to hero one is refused.
                if Refii._used_by(Refii.handle(self.ItemBeingUsed)) == 2 and not Refii._two_is_hero() then
                    if not self.RefiiRefused then
                        self.RefiiRefused = true
                        Refii.notice("", "{REFII_F2_MIRROR_HENCHMAN}", 5, 2)
                    end
                    return
                end
                -- Either player's hero, on the machine that plays it: that player edits their own look.
                local player = Refii.player_of(Refii.handle(self.EntityUsingItem))
                if (player ~= 1 and player ~= 2) or not Refii.player_here(player) then return end
                hero = self.EntityUsingItem
                if not hero:IsAlive() then return end
                questUsed = true
                Refii.publish("{{PlayerKey}}", player)
                heroPlayer = player
                dogFailed = false
                originalPosition = hero:GetPosition()
                originalFacing = Physics.GetFacingVector(hero)
                rotation = 0
                previewFacing = defaultFacing
                Refii.publish("{{RotationKey}}", 0)
                hero:SetPosition({{stand}})
                Physics.SetFacingVector(hero, previewFacing)
                if not RefiiMorphMirror.HoldIdle() then RefiiMorphMirror.End(); return end
                dogStep(dogHold)
                active = true
                RefiiMorphMirror.Touch()
                Refii.publish("{{ActiveKey}}", 1)
            end
            local questAbilities = {
                "HERO_ABILITY_STRENGTH_MELEE_WEAPONS", "HERO_ABILITY_STRENGTH_PHYSIQUE", "HERO_ABILITY_STRENGTH_TOUGHNESS",
                "HERO_ABILITY_SKILL_RANGED_WEAPONS", "HERO_ABILITY_SKILL_ACCURACY", "HERO_ABILITY_SKILL_SPEED",
                "HERO_ABILITY_WILL_LIGHTNING", "HERO_ABILITY_WILL_FIREBALL", "HERO_ABILITY_WILL_SLOW_TIME",
                "HERO_ABILITY_WILL_SWORDS", "HERO_ABILITY_WILL_VORTEX", "HERO_ABILITY_WILL_CHAOS",
                "HERO_ABILITY_WILL_FORCE_PUSH", "HERO_ABILITY_WILL_DEAD_RISING"
            }
            local function questHasSkill(h)
                for _, name in ipairs(questAbilities) do
                    local ability = EHeroAbilityType[name]
                    if ability then
                        local level = Stats.GetHeroAbilityLevel(h, ability)
                        if type(level) == "number" and level > 0 then return true end
                    end
                end
                return false
            end
            local function questSay(text)
                local say = Refii.log or print
                say("[refii-morph-mirror] quest: " .. text)
            end
            local function questSpot(at)
                local function round(value)
                    local tenths = math.floor(value * 10 + 0.5)
                    local whole = math.floor(tenths / 10)
                    return tostring(whole) .. "." .. tostring(tenths - whole * 10)
                end
                return round(at:GetX()) .. " " .. round(at:GetY()) .. " " .. round(at:GetZ())
            end
            local function questAsk(call, ...)
                local ok, value = pcall(call, ...)
                if not ok then return "?" end
                if type(value) == "userdata" then
                    local fine, text = pcall(questSpot, value)
                    return fine and text or "?"
                end
                return tostring(value)
            end
            local function questCrumb()
                local crumb = GetBreadcrumbEntity()
                if crumb and crumb:IsAlive() then return crumb end
            end
            local function questPlace(crumb)
                local from, to = {{position}}, {{stand}}
                for step = 1, 3 do
                    local at = from + (to - from) * (step / 4)
                    at:SetZ(to:GetZ())
                    if Navigation.CanNavigateToPosition(crumb, at) then return at end
                end
                return to
            end
            local function questDrop()
                questReport = nil
                if questPoint and questPoint:IsAlive() then questPoint:Destroy() end
                questPoint = nil
            end
            local function questMarker(at)
                local search = SearchTools.StartNewSearch("marker")
                SearchTools.FilterWithName(search, "{{QuestSpotName}}")
                for _, old in ipairs(SearchTools.GetSearchResults(search)) do
                    if old:IsAlive() then old:Destroy() end
                end
                local point = Debug.CreateEntityAtPosition("MarkerSimple", "{{QuestSpotName}}", at)
                if point and point:IsAlive() then return point end
            end
            local function questTrail(h)
                local crumb = questCrumb()
                local text = "trail primary=" .. questAsk(QuestTracker.IsPrimary, h, "{{questName}}")
                if questPoint and questPoint:IsAlive() then
                    text = text .. " spot=" .. questAsk(questPoint.GetPosition, questPoint)
                end
                if crumb then
                    text = text .. " aim=" .. questAsk(Breadcrumber.GetTargetPosition, crumb)
                        .. " failed=" .. questAsk(Navigation.HasFailed, crumb)
                        .. " path=" .. questAsk(Navigation.GetCurrentPathLength, crumb)
                end
                questSay(text .. " hero=" .. questSpot(h:GetPosition()))
            end
            local function questTick(now)
                if now < questCheck and not questUsed then return end
                questCheck = now + 30
                local h = QuestManager.HeroEntity
                if not h or not h:IsAlive() then return end
                local registered = QuestTracker.IsRegistered(h, "{{questName}}")
                if registered and QuestTracker.IsCompleted(h, "{{questName}}") then
                    questUsed = false
                    questDrop()
                    return
                end
                if not registered or not QuestTracker.IsActive(h, "{{questName}}") then
                    questUsed = false
                    questDrop()
                    if not questHasSkill(h) then return end
                    if not registered then
                        QuestTracker.Register(h, "{{questName}}", "{{questDefinition}}")
                        QuestTracker.Unlock(h, "{{questName}}")
                    end
                    if QuestTracker.SetRewardMoney then QuestTracker.SetRewardMoney(h, "{{questName}}", {{questGold}}) end
                    QuestTracker.SetToAppearOnWorldMap(h, "{{questName}}", true)
                    QuestTracker.SetAsActive(h, "{{questName}}", true)
                    QuestTracker.SetObjectiveTag(h, "{{questName}}", "{{questObjective}}")
                    questMarked = nil
                    return
                end
                if questUsed then
                    if active then return end
                    questUsed = false
                    local purse = Money.Get(h)
                    QuestTracker.ClearAllObjectiveEntities(h, "{{questName}}")
                    questDrop()
                    QuestTracker.SetObjectiveAsCompleted(h, "{{questName}}", "{{questObjective}}")
                    QuestTracker.SetAsCompleted(h, "{{questName}}", true, true)
                    local owed = {{questGold}} - (Money.Get(h) - purse)
                    if owed > 0 then
                        Money.Modify(h, owed)
                        if GUI.DisplayReceivedMoney then GUI.DisplayReceivedMoney(owed) end
                    end
                    return
                end
                if not questTidy then
                    local crumb = questCrumb()
                    if crumb then
                        Breadcrumber.ClearOverriddenTargetPosition(crumb)
                        questTidy = true
                    end
                end
                if mirror and mirror:IsAlive() then
                    if questMarked ~= mirror then
                        local crumb = questCrumb()
                        local at = crumb and questPlace(crumb) or {{stand}}
                        QuestTracker.SetObjectiveLevel(h, "{{questName}}", "")
                        QuestTracker.ClearAllObjectiveEntities(h, "{{questName}}")
                        questDrop()
                        questPoint = questMarker(at)
                        QuestTracker.SetObjectiveBreadcrumbRadius(h, "{{questName}}", ({{position}} - at):GetLength() + {{questMargin}})
                        QuestTracker.SetObjectiveEntity(h, "{{questName}}", questPoint or mirror, true)
                        questMarked = mirror
                        questReport = now + 90
                    elseif questReport and now >= questReport then
                        questReport = nil
                        local ok, err = pcall(questTrail, h)
                        if not ok then questSay("trail: " .. tostring(err)) end
                    end
                elseif questMarked ~= false then
                    QuestTracker.SetObjectiveLevel(h, "{{questName}}", "{{level}}")
                    questMarked = false
                    questDrop()
                end
            end
            local function questStep(now)
                if not questOn or questFailed then return end
                local ok, err = pcall(questTick, now)
                if not ok then
                    questFailed = true
                    questSay(tostring(err))
                end
            end
            local update = QuestManager.Update
            local failed = false
            local function tick()
                local now = Timing.GetWorldFrame()
                if now == frame then return end
                frame = now
                if not IsLevelLoaded("{{level}}") then
                    if active then RefiiMorphMirror.End() end
                    mirror = nil
                    retry = 0
                    entered = false
                    questStep(now)
                    return
                end
                if not entered then
                    entered = true
                    retry = now + 30
                end
                if not mirror or not mirror:IsAlive() then
                    local player = GetPlayerHero()
                    if not player or not player:IsAlive() or now < retry then return end
                    retry = now + 30
                    local search = SearchTools.StartNewSearch("object")
                    SearchTools.FilterWithName(search, "{{EntityName}}")
                    mirror = SearchTools.GetSearchResults(search)[1]
                    if not mirror or not mirror:IsAlive() then
                        mirror = Debug.CreateEntityAtPosition("{{EntityName}}", "{{EntityName}}", {{position}})
                    end
                    if mirror and mirror:IsAlive() then
                        mirror:SetPosition({{position}})
                        Physics.SetFacingVector(mirror, {{mirrorFacing}})
                        GraphicAppearance.SetScale(mirror, {{scale}})
                        Targeted.SetAsTargetable(mirror, true)
                    end
                end
                questStep(now)
                if active then
                    if not hero or not hero:IsAlive() or now < touched or now - touched > 150 then
                        RefiiMorphMirror.End()
                    else
                        if not RefiiMorphMirror.HoldIdle() then RefiiMorphMirror.End(); return end
                        local yaw = Refii.value("{{RotationKey}}") or 0
                        if type(yaw) ~= "number" or yaw ~= yaw or yaw == math.huge or yaw == -math.huge then yaw = 0 end
                        if yaw ~= rotation then
                            rotation = yaw
                            local c, s = math.cos(yaw), math.sin(yaw)
                            local x, y = defaultFacing:GetX(), defaultFacing:GetY()
                            previewFacing = CVector3(x * c - y * s, x * s + y * c, 0)
                        end
                        hero:SetPosition({{stand}})
                        Physics.SetFacingVector(hero, previewFacing)
                        dogStep(dogHold)
                    end
                end
            end
            QuestManager.Update = function(...)
                if not failed then
                    local ok, err = pcall(tick)
                    if not ok then
                        failed = true
                        pcall(RefiiMorphMirror.End)
                        Refii.publish("{{ActiveKey}}", 0)
                        print("[refii-morph-mirror] " .. tostring(err))
                    end
                end
                return update(...)
            end
            SetQuestUpdateFunction(QuestManager.Update)
            if PlutoPermanentsSaveTable then
                AddToPermanentsTables(QuestManager.Update, "RefiiMorphMirrorQuestUpdate")
                AddFunctionsInTableToPermanentsTables(OnActionUseRefiiMorphMirror, "RefiiMorphMirrorUse")
                AddFunctionsInTableToPermanentsTables(RefiiMorphMirror, "RefiiMorphMirrorFunctions")
            end
        end
        """;
    }

    public static byte[] BuildDatabase(byte[] source, byte[]? update, string model, Transform3D pose) =>
        BuildDatabase(source, update, model, pose, out _);

    public static byte[] BuildDatabase(byte[] source, byte[]? update, string model, Transform3D pose, out bool quest)
    {
        quest = false;
        if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 0.000001f)
            throw new InvalidOperationException("The MorphMirror placement is invalid.");
        byte[] database = Engine_GoldenCockRuntime.BuildDatabase(source, update,
            EntityName, ActionName, InteractionDistance, TargetRadius, InteractionDistance, model);
        var patch = GdbPatchBuilder.LoadOrCreatePatchDatabase(database);
        var physics = patch.Entries.Single(entry => entry.Id == Engine_GameHash.Fnv1(EntityName + "PhysicsSimpleComponent"));
        GdbTransformMath.ExtractGdbTransform(pose, out float x, out float y, out float z,
            out float rx, out float ry, out float rz, out float scale);
        void Set(GdbPatchEntry entry, string name, GdbFieldType type, uint value)
        {
            uint hash = Engine_GameHash.Fnv1(name);
            entry.Properties.RemoveAll(property => property.NameHash == hash);
            entry.Properties.Add(new GdbPatchProperty(hash, type, value));
            patch.Names[hash] = name;
        }
        void VectorRecord(string field, float a, float b, float c)
        {
            string name = EntityName + field;
            uint hash = Engine_GameHash.Fnv1(name);
            var vector = new GdbPatchEntry(hash, 1);
            Set(vector, "X", GdbFieldType.Float, BitConverter.SingleToUInt32Bits(a));
            Set(vector, "Y", GdbFieldType.Float, BitConverter.SingleToUInt32Bits(b));
            Set(vector, "Z", GdbFieldType.Float, BitConverter.SingleToUInt32Bits(c));
            patch.Entries.RemoveAll(entry => entry.Id == hash);
            patch.Entries.Add(vector);
            patch.Names[hash] = name;
            Set(physics, field, GdbFieldType.Reference, hash);
        }
        VectorRecord("Position", x, y, z);
        VectorRecord("Rotation", rx, ry, rz);
        Set(physics, "Scale", GdbFieldType.Float, BitConverter.SingleToUInt32Bits(scale));
        quest = Engine_MorphMirrorQuest.AddDefinition(patch, GdbMulti.Build(new[] { source, update }));
        return GdbWriter.Serialize(patch);
    }

    public static byte[] BuildLevelSave(byte[] source)
    {
        var patch = new SaveMapPatch();
        patch.UpsertEntity(EntityName, Record, EntityName);
        patch.GetOrCreateLayer(EntityName).LoadOverride = GdbSaveLoadState.AlwaysOn;
        return SaveMapCompositor.ApplyPatchesToSaveBytes(source, new[] { patch });
    }

    public static byte[] BuildModelMetadata(byte[] source)
    {
        var metadata = Engine_GmdSkeleton.TryParse(source)
            ?? throw new InvalidOperationException("MorphMirror could not read its installed model metadata.");
        var attachments = metadata.Attachments.Where(attachment =>
            !attachment.Name.Equals(TargetMarker, StringComparison.OrdinalIgnoreCase)).ToList();
        attachments.Add(new GmdAttachment(TargetMarker,
            new Transform3D(Basis.Identity, new Vector3(0, 0.85f, -0.5f)), -1));
        return Engine_GmdWriter.Write(metadata, attachments);
    }

    public static void AttachModel(BnkFileSystem mounted, string model)
    {
        if (!mounted.TryGetFile(model, out var original) || !mounted.TryGetFile(model + ".gmd", out var sidecar))
            throw new InvalidOperationException("MorphMirror could not find its installed model and metadata.");
        byte[] geometry = original.ReadAllBytes();
        byte[] metadata = BuildModelMetadata(sidecar.ReadAllBytes());
        mounted.AddVirtualFile(ModelPath, ModelPath, geometry.Length, () => geometry, "Refii");
        mounted.AddVirtualFile(ModelPath + ".gmd", ModelPath + ".gmd", metadata.Length, () => metadata, "Refii");
    }

    public static void Attach(BnkFileSystem mounted, Engine_MorphMirrorPlacement? placement)
    {
        if (placement is not { Enabled: true }) return;
        const string path = "globals/globals.gdb";
        if (!mounted.TryGetFile(path, out var original)) throw new InvalidOperationException("MorphMirror could not find globals.gdb.");
        string model = placement.Models.FirstOrDefault(Engine_MorphMirrorPlacements.IsMirror)
            ?? throw new InvalidOperationException("MorphMirror has no installed mirror model.");
        AttachModel(mounted, model);
        byte[]? update = mounted.TryGetFile(path + ".tu", out var tu) ? tu.ReadAllBytes() : null;
        byte[] database = BuildDatabase(original.ReadAllBytes(), update, ModelPath, placement.Pose, out bool quest);
        if (!quest) GD.PushWarning("[morph-mirror] The installed game states no quest definition: the Mirror has no quest.");
        string scenario = placement.Scenario.ToLowerInvariant();
        string levelSave = $"worlds/{placement.World}/{placement.LevelPath}/{scenario}/{scenario}.save".Replace('\\', '/').ToLowerInvariant();
        if (!mounted.TryGetFile(levelSave, out var originalSave))
            throw new InvalidOperationException("MorphMirror could not find its installed level placement list.");
        byte[] save = BuildLevelSave(originalSave.ReadAllBytes());
        string script = BuildScript(placement, quest);
        if (Refii.Lua.Engine_LuaDecompiler.Available &&
            !Refii.Lua.Engine_LuaDecompiler.TryCheckSource(script, "@refii/morph-mirror", out string error))
            throw new InvalidOperationException(error);
        string previous = mounted.TryGetFile(ModLua.InitKey, out var init) ? Encoding.UTF8.GetString(init.ReadAllBytes()) : string.Empty;
        byte[] bootstrap = Encoding.UTF8.GetBytes(previous + "\n" + script);
        mounted.AddVirtualFile(path + ".tu", path + ".tu", database.Length, () => database, "Refii");
        mounted.AddVirtualFile(levelSave, levelSave, save.Length, () => save, "Refii");
        mounted.AddVirtualFile(ModLua.InitKey, ModLua.InitKey, bootstrap.Length, () => bootstrap, "Refii");
        if (quest) Engine_MorphMirrorQuest.AttachText(mounted);
    }
}
