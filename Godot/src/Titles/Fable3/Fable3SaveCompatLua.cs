namespace Refii.Titles.Fable3;

using Refii.Save;

/// <summary>
/// FABLE 3'S SAVE HOLDS THE GAME'S OWN SCRIPT STATE ONLY; ours goes beside it.
/// </summary>
/// <remarks>
/// <para>THE CONTRACT, from the binary. <c>lhSaveManager_WriteSave</c> (TU3 0x822F9A58 / disc 0x822F6100) writes
/// the Lua section through <c>sub_8231FBD0</c> (TU3, bl at 0x822FA1AC / disc <c>sub_82318CD8</c> at 0x822F6854):
/// <c>sub_8231FFD8</c> calls the global <c>GetSaveTable</c> by name and Pluto persists its table with the
/// permanents. A value in <c>PlutoPermanentsSaveTable</c> is written by NAME (the FNV hash of its path:
/// <c>saveloadsystem.lua</c> <c>AddToPermanentsTables</c>; <c>postscriptsloaded.lua</c> names
/// <c>Fable2Scripts</c> "Lua_F2S", <c>BaseObjects</c> "Lua_BO", <c>WatchDog</c> "Lua_WatchDog", at every world init
/// in <c>lhLuaScriptSystem_RunPostLoadScripts</c>); anything else by value. A load runs
/// <c>lhLuaScriptSystem_LoadScriptSave</c> (TU3 0x82320140 / disc 0x82319248), which unpersists the section
/// and calls the global <c>LoadScriptSave</c> by name (<c>sub_82320690</c>); a name the load does not know is
/// nil (warning at TU3 0x822CBF6C / disc 0x822CDA24), and a thread frame whose function is nil faults
/// (TU3 0x822CCCA4..0x822CCCB0 / disc 0x822CE75C..0x822CE768).</para>
/// <para>WHAT IS OURS, AND WHERE IT GOES. <see cref="Prologue"/> (first in the core chunk) opens the shared
/// sidecar (<see cref="Engine_SaveSidecarLua"/>). <see cref="TailSource"/> (run after the core, the mods' and the
/// camera chunk: <c>mod_lua_hooks.cpp</c> <c>kCoreTailKey</c>) is the outermost <c>GetSaveTable</c> /
/// <c>LoadScriptSave</c>:
/// <list type="bullet">
/// <item>Keys of ours on the save table (<c>RefiiActing</c>, <c>RefiiMods</c>, a mod's) go to the sidecar, and
/// come back into the loaded table before the chain below reads them.</item>
/// <item>A function of ours standing where the game named a shipped one (a mod's wrapper on
/// <c>CombatInfo.Update</c>, installed at <c>lua_ready</c> after <c>postscriptsloaded.lua</c>) is swapped for the
/// shipped one while the save is built and written, and put back after (<c>RefiiSaveCompat.Saved</c>, from
/// the <c>lhSaveManager_WriteSave</c> hook). The save then holds the shipped function by its shipped name.
/// After a load, where the loaded tables hold that shipped function at that key (a class table the save
/// copied by value), ours goes back in. Tables only: a thread's frame keeps what it runs.</item>
/// <item>A mod's own changes to the game's tables (data, not functions) are the mod's to take and give back
/// (<c>Refii.on_save</c>, Fable3CoreLua): the take runs here, the give after the write.</item>
/// <item><c>RefiiSaveCompat.BeforeLoad</c> (at <c>lhLuaScriptSystem_LoadScriptSave</c>'s entry, before the
/// unpersist) answers the name of <c>Refii.run_as_player</c> with the body a save written before kept a
/// frame of (<c>Refii._run_as_player_frames</c>).</item>
/// </list></para>
/// </remarks>
public static class Fable3SaveCompatLua
{
	/// <summary>The chunk the host runs after the core, mod and camera chunks.</summary>
	public const string TailKey = "refii/core_tail.lua";

	/// <summary>First in the core chunk: <c>RefiiSaveCompat</c>, the sidecar's functions.</summary>
	public const string Prologue = """
		-- Refii save compatibility, first (Fable3SaveCompatLua.cs Prologue): the save's sidecar.
		if RefiiSaveCompat == nil then
			local S = { names = {}, by_name = {} }
			RefiiSaveCompat = S

		""" + Engine_SaveSidecarLua.Functions + """
		end

		""";

	/// <summary>The outermost <c>GetSaveTable</c> / <c>LoadScriptSave</c>, and the calls the native hooks make.</summary>
	public const string TailSource = """
		-- Refii save integrity, Fable 3 (Fable3SaveCompatLua.cs): the outermost GetSaveTable / LoadScriptSave.
		if RefiiSaveCompat ~= nil and not RefiiSaveCompat.guarded and type(GetSaveTable) == "function"
			and type(LoadScriptSave) == "function" and type(PlutoPermanentsSaveTable) == "table" and FNVHash ~= nil then
			local SC = RefiiSaveCompat
			SC.guarded = true
			-- where a load put ours back into a table the save copied: [table] = { [key] = { ours, hash } }
			SC.placed = setmetatable({}, { __mode = "k" })

			local function log(text)
				if Refii ~= nil and Refii.log ~= nil then
					Refii.log("[save-compat] " .. text)
				end
			end

			-- A Lua function one of our chunks made: the host runs each as "=refii/<key>" (RunComposed).
			local function Ours(f)
				local info = debug.getinfo(f, "S")
				return info ~= nil and type(info.source) == "string" and string.sub(info.source, 1, 7) == "=refii/"
			end

			-- The functions the game named, by name hash.
			local function Named()
				local named = {}
				for value, hash in pairs(PlutoPermanentsSaveTable) do
					if type(value) == "function" then
						named[hash] = value
					end
				end
				return named
			end

			-- found(table, key, ours, hash) for every function of ours with no name standing where the game named
			-- a shipped one: walked as AddFunctionsInTableToPermanentsTables walks (string keys, the
			-- SaveLoadPermanentsExclusions skipped), keys sorted and ours ("Refii...") last, so a shipped table
			-- is met at its own path.
			local function Standing(named, found)
				local seen = { [SC] = true }
				local excluded = type(SaveLoadPermanentsExclusions) == "table" and SaveLoadPermanentsExclusions or {}
				local function visit(t, path, ns)
					seen[t] = true
					local keys, late = {}, {}
					for k, v in pairs(t) do
						local kind = type(v)
						if type(k) == "string" and (kind == "function" or (kind == "table" and not seen[v] and not excluded[k])) then
							if string.sub(k, 1, 5) == "Refii" then
								late[#late + 1] = k
							else
								keys[#keys + 1] = k
							end
						end
					end
					table.sort(keys)
					table.sort(late)
					for _, k in ipairs(late) do
						keys[#keys + 1] = k
					end
					for _, k in ipairs(keys) do
						local v = rawget(t, k)
						local name = path == "" and k or (path .. "." .. k)
						if type(v) == "function" then
							if PlutoPermanentsSaveTable[v] == nil and Ours(v) then
								local hash = FNVHash("Lua_" .. ns .. "." .. name)
								local dog = string.match(name, "^WatchDog%.(.+)$")
								if dog ~= nil and named[FNVHash("Lua_WatchDog." .. dog)] ~= nil then
									hash = FNVHash("Lua_WatchDog." .. dog)
								end
								if named[hash] ~= nil then
									found(t, k, v, hash)
								end
							end
						elseif type(v) == "table" and not seen[v] then
							visit(v, name, ns)
						end
					end
				end
				if type(Fable2Scripts) == "table" then
					visit(Fable2Scripts, "", "F2S")
				end
				if type(BaseObjects) == "table" and not seen[BaseObjects] then
					visit(BaseObjects, "", "BO")
				end
			end

			local function hooks(step)
				if Refii == nil or type(Refii._save_hooks) ~= "table" then
					return
				end
				for name, hook in pairs(Refii._save_hooks) do
					if type(hook) == "table" and type(hook[step]) == "function" then
						local ok, err = pcall(hook[step])
						if not ok then
							log(tostring(name) .. "'s " .. step .. " failed: " .. tostring(err))
						end
					end
				end
			end

			-- As the save is built: the shipped functions back where ours stand, then each mod's take.
			local function Take()
				local named = Named()
				local held = {}
				local function swap(t, k, ours, hash)
					local shipped = named[hash]
					if shipped ~= nil and rawget(t, k) == ours then
						rawset(t, k, shipped)
						held[#held + 1] = { t, k, ours, shipped }
					end
				end
				Standing(named, swap)
				for t, keys in pairs(SC.placed) do
					for k, item in pairs(keys) do
						swap(t, k, item[1], item[2])
					end
				end
				SC.held = held
				hooks("take")
				return #held
			end

			-- Once the save is written (the lhSaveManager_WriteSave hook): ours back, then each mod's give.
			function SC.Saved()
				local held = SC.held
				if held == nil then
					return
				end
				SC.held = nil
				for i = #held, 1, -1 do
					local item = held[i]
					if rawget(item[1], item[2]) == item[4] then
						rawset(item[1], item[2], item[3])
					end
				end
				hooks("give")
			end

			-- After a load: ours back where the loaded tables hold the shipped function it replaces, at its key.
			local function PutBack(loaded)
				local by_hash = {}
				Standing(Named(), function(t, k, ours, hash)
					local keys = by_hash[hash]
					if keys == nil then
						keys = {}
						by_hash[hash] = keys
					end
					keys[k] = ours
				end)
				if next(by_hash) == nil then
					return 0
				end
				local permanents = PlutoPermanentsSaveTable
				local seen, stack, back = {}, { loaded }, 0
				while #stack > 0 do
					local t = stack[#stack]
					stack[#stack] = nil
					if not seen[t] and permanents[t] == nil then
						seen[t] = true
						for k, v in next, t do
							if type(v) == "function" then
								local hash = type(k) == "string" and permanents[v] or nil
								local ours = hash ~= nil and by_hash[hash] ~= nil and by_hash[hash][k] or nil
								if ours ~= nil then
									rawset(t, k, ours)
									local keys = SC.placed[t]
									if keys == nil then
										keys = {}
										SC.placed[t] = keys
									end
									keys[k] = { ours, hash }
									back = back + 1
								end
							elseif type(v) == "table" then
								stack[#stack + 1] = v
							end
							if type(k) == "table" then
								stack[#stack + 1] = k
							end
						end
						local mt = debug.getmetatable(t)
						if type(mt) == "table" then
							stack[#stack + 1] = mt
						end
					end
				end
				return back
			end

			-- At lhLuaScriptSystem_LoadScriptSave's entry, before the unpersist: a save written before the
			-- acting records holds a thread parked in Refii.run_as_player's old body by that name.
			function SC.BeforeLoad()
				local load = PlutoPermanentsLoadTable
				if type(load) == "table" and Refii ~= nil and type(Refii._run_as_player_frames) == "function" then
					rawset(load, FNVHash("Lua_F2S.Refii.run_as_player"), Refii._run_as_player_frames)
				end
			end

			local outer_get = GetSaveTable
			GetSaveTable = function(...)
				SC.Saved()
				local t = outer_get(...)
				if type(t) ~= "table" then
					return t
				end
				local took, count = pcall(Take)
				if not took then
					log("putting the shipped functions back for the save failed: " .. tostring(count))
				end
				local ok, moved, kept = pcall(SC.Write, t, log)
				if not ok then
					log("keeping our keys beside the save failed (" .. tostring(moved) .. "); they are left out of it")
					for k, _ in pairs(t) do
						if type(k) ~= "string" or not SC.ShippedKeys[k] then
							rawset(t, k, nil)
						end
					end
				elseif #moved > 0 then
					log(#moved .. " keys of ours kept beside the save (" .. table.concat(moved, ", ") .. ")"
						.. (kept and "" or " NOT KEPT (no sidecar here)"))
				end
				return t
			end

			local outer_load = LoadScriptSave
			LoadScriptSave = function(loaded_table, ...)
				if type(loaded_table) == "table" then
					local ok, err = pcall(SC.Read, loaded_table, log)
					if not ok then
						log("putting our keys back from the sidecar failed: " .. tostring(err))
					end
					local placed, back = pcall(PutBack, loaded_table)
					if not placed then
						log("putting our functions back after the load failed: " .. tostring(back))
					elseif back > 0 then
						log(back .. " of our functions put back where the save holds the shipped ones they replace")
					end
				end
				return outer_load(loaded_table, ...)
			end
		end

		""";
}
