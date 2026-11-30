using System.Text;
using Godot;
using Refii.Bnk;

namespace Refii.Titles.Fable2;

using Refii.Save;

/// <summary>
/// Keeps a save's Lua section whole: written without a crash, loaded without a lost manager.
/// </summary>
/// <remarks>
/// <para>THE CONTRACT. The save's Lua section is the table <c>GetSaveTable</c> returns, written by
/// Pluto (TU1 <c>sub_8245C7B8</c>, the last section <c>lhSaveManager_WriteSave</c> 0x82445DB8 writes, in
/// place). A value in <c>PlutoPermanentsSaveTable</c> is written by NAME, the FNV hash of its path
/// (<c>saveloadsystem.lua</c> <c>AddToPermanentsTables</c>); anything else by value, with its upvalues,
/// environment and metatable. A C function cannot be written by value: Pluto raises (TU1
/// <c>pluto_persistfunction</c> 0x82BFA4D0), the persist runs under no pcall, and the game VM's panic
/// (TU1 0x824517D8, logged by <c>rex_lhLua_GamePanic</c>) is followed by <c>exit(1)</c>: the file is
/// left without its Lua section. The game names its own functions once, after its startup scripts
/// (<c>postscriptsloaded.lua</c>: <c>Fable2Scripts</c> as "Lua_F2S", <c>BaseObjects</c> as "Lua_BO");
/// ours come later and are named by <see cref="TailSource"/>.</para>
/// <para>THE STUB. A save writes every running coroutine, and a frame's function goes out by name.
/// On load <c>pluto_unpersist</c> (TU1 0x82BFBF90, type 0x65) looks the hash up in
/// <c>PlutoPermanentsLoadTable</c> with <c>lua_gettable</c> and registers whatever comes back, nil
/// included; <c>pluto_unpersistthread</c> (0x82BFBA60) then rebuilds the frame's pc from that
/// function's code and reads through the nil (0x82BFBC10). A console title update's WatchDogs in a
/// save brought over from the Xbox 360 are the case seen (2026-10-24, beta 6). The lookup honours
/// <c>__index</c>, so an unknown hash resolves to a stub: a LUA function whose body is
/// <see cref="StubMoves"/> MOVE no-ops and a return, so a frame resumed at any saved pc runs off the
/// end, returns nothing, and its coroutine ends. Only a permanent's key is stubbed: <c>FNVHash</c>
/// pushes a light userdata (TU1 <c>LuaAPI_FNVHash</c> 0x82465680 tags the value 2, 0x824656E4). A
/// save whose Lua section is missing unpersists nothing and <c>LoadScriptSave</c> is handed the
/// permanents table itself, reading <c>QuestSave</c>, <c>AISave</c>, ... by NAME: those read nil.</para>
/// <para><see cref="Source"/> is appended to the core chunk (<c>LoadStartupScripts</c> runs
/// <c>InitialisePermanentsLoadTable</c> first, so the load table exists there exactly when a save is
/// being loaded); <see cref="TailSource"/> is the chunk the host runs after every mod's
/// (<c>mod_lua_hooks.cpp</c> <c>kCoreTailKey</c>).</para>
/// </remarks>
public static class Engine_SaveCompatLua
{
	/// <summary>The stub's no-ops. A saved pc past this many instructions would read off the end
	/// of its code; the game's own coroutine bodies are hundreds of instructions at most.</summary>
	public const int StubMoves = 8192;

	/// <summary>The chunk the host runs after the core and mod chunks.</summary>
	public const string TailKey = "refii/core_tail.lua";

	public static readonly string Source = Build();

	/// <summary>
	/// Appends <see cref="Source"/> to the title's core chunk <paramref name="coreChunk"/> (Fable 2's is
	/// `refii/core_init.lua`), which must already be in the mount, and mounts <see cref="TailSource"/>.
	/// </summary>
	public static void Attach(BnkFileSystem mounted, string coreChunk)
	{
		foreach ((string name, string text) in new[] { ("@refii/save-compat-first", Prologue), ("@refii/save-compat", Source), ("@refii/core_tail", TailSource) })
		{
			if (Refii.Lua.Engine_LuaDecompiler.Available &&
				!Refii.Lua.Engine_LuaDecompiler.TryCheckSource(text, name, out string error))
			{
				GD.PushError($"[save-compat] {name} does not compile and is NOT run: {error}");
				return;
			}
		}

		string previous = mounted.TryGetFile(coreChunk, out var core)
			? Encoding.UTF8.GetString(core.ReadAllBytes())
			: string.Empty;
		byte[] bytes = Encoding.UTF8.GetBytes(Prologue + "\n" + previous + "\n" + Source);
		mounted.AddVirtualFile(coreChunk, coreChunk, bytes.Length, () => bytes, "Refii");
		byte[] tail = Encoding.UTF8.GetBytes(TailSource);
		mounted.AddVirtualFile(TailKey, TailKey, tail.Length, () => tail, "Refii");
	}

	/// <summary>
	/// WHAT A STOCK GAME CAN RESOLVE, run first in the core chunk, before any function of ours exists.
	/// <list type="bullet">
	/// <item>Every permanent the shipped startup scripts registered is in <c>PlutoPermanentsSaveTable</c>
	/// by now (<c>postscriptsloaded.lua</c> names <c>Fable2Scripts</c> / <c>BaseObjects</c>, the classes
	/// register as they are made): that set, by value and by hash, is the stock one.</item>
	/// <item>Later registrations go through the global <c>AddToPermanentsTables</c> (saveloadsystem.lua:8;
	/// <c>AddFunctionsInTableToPermanentsTables</c> and the quest modules' <c>AddQuestToPermanentsTables</c>
	/// call it by name): a name that holds "Refii" is ours (<c>C.Permanent</c>'s "Refii.", Decorate's), any
	/// other a shipped one (the quest modules load on demand).</item>
	/// <item>A function of ours that replaces a shipped one is written, where the save reaches it, under
	/// the shipped function's hash (<see cref="TailSource"/>): the one given to <c>C.Permanent</c>, else
	/// the shipped function at the same path ("Refii.&lt;path&gt;" / "RefiiPatch.&lt;path&gt;" →
	/// "Lua_F2S.&lt;path&gt;", "RefiiPatch.BO.&lt;path&gt;" → "Lua_BO.&lt;path&gt;"), and put back after the load
	/// where the loaded tables hold that shipped function at its key (<c>Reapply</c>).</item>
	/// <item>THE SIDECAR: every key of the save table that is not the game's goes beside the save, into
	/// player one's store blob "refii.lua.save" (objects of the save by their path in it, the heroes by
	/// player, our functions by name), and comes back into the loaded table before the save chain reads it.</item>
	/// </list>
	/// </summary>
	public const string Prologue = """
		-- Refii save compatibility, first (Engine_SaveCompatLua.cs Prologue): the stock permanents, and
		-- the save's sidecar for everything of ours.
		if RefiiSaveCompat == nil and PlutoPermanentsSaveTable ~= nil and FNVHash ~= nil then
			local S = { stock_value = {}, stock_hash = {}, stock_by_hash = {}, ours = {}, names = {}, by_name = {},
				shipped_of = {} }
			RefiiSaveCompat = S
			for value, hash in pairs(PlutoPermanentsSaveTable) do
				S.stock_value[value] = true
				S.stock_hash[hash] = true
				S.stock_by_hash[hash] = value
			end

			function S.Mark(value, name, hash)
				S.ours[value] = hash
				S.names[value] = name
				S.by_name[name] = value
			end

			local shipped_add = AddToPermanentsTables
			if shipped_add ~= nil then
				AddToPermanentsTables = function(value, name)
					if type(name) == "string" then
						local hash = FNVHash(name)
						if string.find(name, "Refii", 1, true) ~= nil then
							S.Mark(value, name, hash)
						else
							S.stock_value[value] = true
							S.stock_hash[hash] = true
							S.stock_by_hash[hash] = value
						end
					end
					return shipped_add(value, name)
				end
			end

			-- A permanent a stock game does not define.
			function S.IsOurs(value)
				if S.stock_value[value] then
					return false
				end
				if S.ours[value] ~= nil then
					return true
				end
				local hash = PlutoPermanentsSaveTable[value]
				return hash ~= nil and not S.stock_hash[hash]
			end

			local function stock(hash)
				local value = hash ~= nil and S.stock_by_hash[hash] or nil
				return value ~= nil and S.ours[value] == nil
			end

			-- The stock hash a function of ours is written under where it replaces a shipped one, or nil.
			function S.StockAlias(value)
				local shipped = S.shipped_of[value]
				if shipped ~= nil and S.ours[shipped] == nil then
					local hash = PlutoPermanentsSaveTable[shipped]
					if hash ~= nil and S.stock_hash[hash] then
						return hash
					end
				end
				local name = S.names[value]
				if type(name) ~= "string" then
					return nil
				end
				local candidates = {}
				local core = string.match(name, "^Refii%.(.+)$")
				local base = string.match(name, "^RefiiPatch%.BO%.(.+)$")
				local patch = string.match(name, "^RefiiPatch%.(.+)$")
				if core ~= nil then
					candidates = { "Lua_F2S." .. core, "Lua_BO." .. core }
				elseif base ~= nil then
					candidates = { "Lua_BO." .. base }
				elseif patch ~= nil then
					candidates = { "Lua_F2S." .. patch }
				end
				for _, candidate in ipairs(candidates) do
					local hash = FNVHash(candidate)
					if stock(hash) then
						return hash
					end
				end
				return nil
			end

			-- Which of our functions to put back where a load gives the shipped one it replaced: by the
			-- shipped function and the key it sits at (the last part of our function's name).
			function S.Reapply()
				local map = {}
				for value in pairs(S.ours) do
					local hash = type(value) == "function" and S.StockAlias(value) or nil
					local shipped = hash ~= nil and S.stock_by_hash[hash] or nil
					local key = shipped ~= nil and string.match(S.names[value] or "", "([^%.]+)$") or nil
					if key ~= nil then
						map[shipped] = map[shipped] or {}
						map[shipped][key] = value
					end
				end
				return map
			end

			-- THE SIDECAR. A save's own table holds the game's four keys only (saveloadsystem.lua:81
			-- GetSaveTable builds them; :91 LoadScriptSave reads them by name); every other key the save
			-- chain adds (RefiiCoop, RefiiDecorate, RefiiMods, a mod's own) is kept in player one's store as
			-- the blob "refii.lua.save" (refii_blob_refii.lua.save.bin beside refii_player.txt), written with
			-- the save's other files after the package write and read before the guest unpersists the save
			-- (player_state_hooks.cpp rex_lhSaveManager_LoadFromDevice). Values that are objects of the save
			-- (threads, entities, tables of the shipped part) are written as their path in the save table;
			-- the heroes by player; our functions by name. Each entry carries the save's shape (S.Shape);
			-- the last three are kept, and an entry whose values are objects of the save is used only for the
			-- save of the same shape (a fail-quest restart's older save, a save a stock game wrote since).
			S.ShippedKeys = { QuestSave = true, AISave = true, GeneralScriptSave = true, CameraSave = true }
			S.BlobKey = "refii.lua.save"

			local function token(k)
				local kind = type(k)
				if kind == "string" then
					return "s" .. k
				elseif kind == "number" then
					return "n" .. tostring(k)
				elseif kind == "boolean" then
					return k and "b1" or "b0"
				elseif kind == "userdata" then
					return "u" .. tostring(k)
				end
				return nil
			end

			-- Paths of the save's objects (tables, threads, userdata) from `root`, through keys a path can
			-- name, and the save's shape: how many of each the walk met.
			function S.Index(root)
				local paths, seen = {}, {}
				local tables, threads, userdata, pairs_ = 0, 0, 0, 0
				local queue, first = { { root, {} } }, 1
				seen[root] = true
				local permanents = PlutoPermanentsSaveTable
				while first <= #queue do
					local item = queue[first]
					queue[first] = false
					first = first + 1
					local t, path = item[1], item[2]
					tables = tables + 1
					for k, v in next, t do
						pairs_ = pairs_ + 1
						local kind = type(v)
						if (kind == "table" or kind == "thread" or kind == "userdata") and not seen[v]
							and not (permanents ~= nil and permanents[v] ~= nil) then
							seen[v] = true
							local tk = token(k)
							if tk ~= nil then
								local child = {}
								for i = 1, #path do
									child[i] = path[i]
								end
								child[#child + 1] = tk
								paths[v] = child
								if kind == "table" then
									queue[#queue + 1] = { v, child }
								elseif kind == "thread" then
									threads = threads + 1
								else
									userdata = userdata + 1
								end
							end
						end
					end
				end
				return paths, string.format("%d/%d/%d/%d", tables, threads, userdata, pairs_)
			end

			function S.Resolve(root, path)
				local at = root
				for _, tk in ipairs(path) do
					if type(at) ~= "table" then
						return nil
					end
					local kind, text = string.sub(tk, 1, 1), string.sub(tk, 2)
					local nextv = nil
					if kind == "s" then
						nextv = rawget(at, text)
					elseif kind == "n" then
						nextv = rawget(at, tonumber(text))
					elseif kind == "b" then
						nextv = rawget(at, text == "1")
					elseif kind == "u" then
						for k, v in next, at do
							if type(k) == "userdata" and tostring(k) == text then
								nextv = v
								break
							end
						end
					end
					if nextv == nil then
						return nil
					end
					at = nextv
				end
				return at
			end

			-- Lua text for `value`; `refs` counts the values written as objects of the save.
			function S.Encode(value, paths, refs, depth)
				local kind = type(value)
				if kind == "nil" then
					return "nil"
				elseif kind == "boolean" then
					return value and "true" or "false"
				elseif kind == "number" then
					if value ~= value or value == math.huge or value == -math.huge then
						return "nil"
					end
					return string.format("%.17g", value)
				elseif kind == "string" then
					return string.format("%q", value)
				end
				local path = paths[value]
				if path ~= nil then
					refs.n = refs.n + 1
					local parts = {}
					for i, tk in ipairs(path) do
						parts[i] = string.format("%q", tk)
					end
					return "{r={" .. table.concat(parts, ",") .. "}}"
				end
				local hero = S.HeroOf ~= nil and S.HeroOf(value) or nil
				if hero ~= nil then
					return "{h=" .. hero .. "}"
				end
				if kind == "function" then
					local name = S.names[value]
					if name ~= nil then
						return "{f=" .. string.format("%q", name) .. "}"
					end
					refs.dropped = refs.dropped + 1
					return "nil"
				end
				if kind ~= "table" or (depth or 0) > 32 or refs.open[value] then
					refs.dropped = refs.dropped + 1
					return "nil"
				end
				refs.open[value] = true
				local parts = {}
				for k, v in next, value do
					local ek = S.Encode(k, paths, refs, (depth or 0) + 1)
					if ek ~= "nil" then
						parts[#parts + 1] = "{" .. ek .. "," .. S.Encode(v, paths, refs, (depth or 0) + 1) .. "}"
					end
				end
				refs.open[value] = nil
				return "{t={" .. table.concat(parts, ",") .. "}}"
			end

			function S.Decode(node, root, lost)
				if type(node) ~= "table" then
					return node
				end
				if node.r ~= nil then
					local value = root ~= nil and S.Resolve(root, node.r) or nil
					if value == nil then
						lost.n = lost.n + 1
					end
					return value
				elseif node.h ~= nil then
					return S.Hero ~= nil and S.Hero(node.h) or nil
				elseif node.f ~= nil then
					local value = S.by_name[node.f]
					if value == nil then
						lost.n = lost.n + 1
					end
					return value
				elseif node.t ~= nil then
					local t = {}
					for _, pair in ipairs(node.t) do
						local k = S.Decode(pair[1], root, lost)
						if k ~= nil then
							t[k] = S.Decode(pair[2], root, lost)
						end
					end
					return t
				end
				return nil
			end

			local function read_text(key)
				if Refii == nil or Refii._lua_state_get == nil then
					return ""
				end
				local pieces, offset = {}, 0
				while true do
					local piece = Refii._lua_state_get(key, offset)
					if type(piece) ~= "string" or piece == "" then
						break
					end
					pieces[#pieces + 1] = piece
					offset = offset + #piece
				end
				return table.concat(pieces)
			end

			-- THE STOCK NAMES beside every save (player one's blob "refii.lua.stock"): every hash and string
			-- the game itself registered (S.stock_hash), merged with the list already there — a name never
			-- stops being stock, and an earlier session's quest modules stay listed. The host's strict check
			-- of the game's files reads it (Engine_SaveLuaCheck.StockNames). One line a name: eight hex digits,
			-- or "s:" and the text.
			S.StockKey = "refii.lua.stock"
			function S.WriteStock()
				if Refii == nil or Refii._lua_state_put == nil then
					return
				end
				local seen, lines = {}, {}
				local function add(line)
					if line ~= nil and line ~= "" and not seen[line] then
						seen[line] = true
						lines[#lines + 1] = line
					end
				end
				for line in string.gmatch(read_text(S.StockKey), "[^\n]+") do
					add(line)
				end
				for hash in pairs(S.stock_hash) do
					local kind = type(hash)
					if kind == "userdata" then
						local hex = string.match(tostring(hash), "(%x%x%x%x%x%x%x%x)$")
						add(hex ~= nil and string.lower(hex) or nil)
					elseif kind == "string" then
						add("s:" .. hash)
					end
				end
				table.sort(lines)
				Refii._lua_state_put(S.StockKey, table.concat(lines, "\n"))
			end

			local function read_blob()
				local text = read_text(S.BlobKey)
				if text == "" then
					return {}
				end
				local chunk = loadstring(text, "=refii-save-sidecar")
				if chunk == nil then
					return {}
				end
				setfenv(chunk, {})
				local ok, entries = pcall(chunk)
				return ok and type(entries) == "table" and entries or {}
			end

			-- At the save: every key of `root` that is not the game's goes to the sidecar. Returns their names.
			function S.Write(root, log)
				local moved, names = {}, {}
				for k, v in next, root do
					if type(k) ~= "string" or not S.ShippedKeys[k] then
						moved[k] = v
						names[#names + 1] = tostring(k)
					end
				end
				for k in pairs(moved) do
					rawset(root, k, nil)
				end
				if Refii == nil or Refii._lua_state_put == nil then
					return names, false
				end
				local paths, shape = S.Index(root)
				local refs = { n = 0, dropped = 0, open = {} }
				local parts = {}
				for k, v in pairs(moved) do
					local before = refs.n
					local text = S.Encode(v, paths, refs, 0)
					parts[#parts + 1] = "{k=" .. string.format("%q", tostring(k)) .. ",bound=" .. tostring(refs.n > before)
						.. ",v=" .. text .. "}"
				end
				local entries = { "{shape=" .. string.format("%q", shape) .. ",keys={" .. table.concat(parts, ",") .. "}}" }
				for _, old in ipairs(read_blob()) do
					if #entries < 3 and type(old) == "table" and old.shape ~= shape and old.text ~= nil then
						entries[#entries + 1] = old.text
					end
				end
				-- each entry keeps its own text, so the next save can keep it as it is
				local out = {}
				for i, e in ipairs(entries) do
					out[i] = "(function() local e = " .. e .. " e.text = " .. string.format("%q", e) .. " return e end)()"
				end
				Refii._lua_state_put(S.BlobKey, "return {" .. table.concat(out, ",") .. "}")
				if refs.dropped > 0 and log ~= nil then
					log(refs.dropped .. " values under " .. table.concat(names, ", ") .. " are no data the sidecar can hold; left out")
				end
				return names, true
			end

			-- At the load, before the save chain reads it: the keys the save's sidecar keeps for this save go
			-- back into the loaded table (a key the save itself still has — an earlier build's — wins).
			function S.Read(root, log)
				local entries = read_blob()
				if #entries == 0 then
					return 0
				end
				local paths, shape = S.Index(root)
				local exact = nil
				for _, e in ipairs(entries) do
					if type(e) == "table" and e.shape == shape then
						exact = e
						break
					end
				end
				local newest = entries[1]
				local restored, dropped = 0, 0
				local seen = {}
				for _, e in ipairs({ exact, newest }) do
					if type(e) == "table" and type(e.keys) == "table" then
						for _, item in ipairs(e.keys) do
							local k = type(item) == "table" and item.k or nil
							if k ~= nil and not seen[k] and rawget(root, k) == nil then
								if e == exact or not item.bound then
									seen[k] = true
									local lost = { n = 0 }
									rawset(root, k, S.Decode(item.v, root, lost))
									restored = restored + 1
									dropped = dropped + lost.n
								end
							end
						end
					end
				end
				if log ~= nil then
					log(restored .. " of our keys put back from the save's sidecar" .. (exact ~= nil and "" or
						" (none of its " .. #entries .. " entries is this save's: what holds threads of the save is left out)")
						.. (dropped > 0 and (", " .. dropped .. " values not found again") or ""))
				end
				return restored
			end
		end

		""";

	/// <summary>
	/// The core level of the save chain, marked: <c>RefiiSaveCore.get</c>/<c>.load</c> are the game's own
	/// <c>GetSaveTable</c>/<c>LoadScriptSave</c> with the core's wrappers only, and <c>.reached</c> says a
	/// load got that far. Every wrapper installed after the core chunk (Decorate, the mods) sits
	/// outside it; <see cref="TailSource"/> falls back to it when one of them throws.
	/// </summary>
	private const string CoreMarker = """
		if GetSaveTable ~= nil and LoadScriptSave ~= nil and RefiiSaveCore == nil then
			RefiiSaveCore = { get = GetSaveTable }
			local core_load = LoadScriptSave
			RefiiSaveCore.load = function(loaded_table)
				RefiiSaveCore.reached = true
				return core_load(loaded_table)
			end
			LoadScriptSave = RefiiSaveCore.load
		end

		""";

	/// <summary>
	/// THE SAVE CHAIN'S OUTERMOST LEVEL, run after every mod.
	/// <list type="bullet">
	/// <item>NAMES FOR OUR FUNCTIONS. Every function under <c>Fable2Scripts</c>/<c>BaseObjects</c> that is
	/// not yet a permanent — a wrapper the core, Decorate or a mod put on a shipped table, a mod's own
	/// global — is named "RefiiPatch" + its path, the way <c>postscriptsloaded.lua</c> names the game's
	/// (keys in sorted order, so the same scripts give the same names). A mod wrapper the game keeps by
	/// value (<c>combatinfo.lua</c> stores <c>Func = CombatStates[name]</c>) is then written by name and
	/// loads as the running scripts' function, not a frozen copy of the saving session's. On a load,
	/// each path's current function also answers that path's name, so a save made with a mod that is
	/// gone loads the game's own function there. Once, at startup, like the game's: a closure made
	/// later carries per-object state and stays written by value.</item>
	/// <item>GetSaveTable. A wrapper that throws (it runs under <c>lua_cpcall</c>, TU1
	/// <c>sub_82458420</c>) gave a save with no Lua section; the table comes from the core level instead,
	/// then from the game's own function, and the failure is logged. Before it is written, the table is
	/// walked the way Pluto walks it, and any C function that is not a permanent is named
	/// "RefiiCFn" + its path: written by name, it loads as the stub, where by value it ended the
	/// game part-way through the write.</item>
	/// <item>THE SAVE HOLDS NOTHING OF OURS (issue #120). Our keys go to the sidecar; then the table is
	/// walked as Pluto walks it, our functions that replace shipped ones are written under the shipped
	/// names, and anything else of ours — a frame's function (the stock load faults in
	/// <c>pluto_unpersistthread</c>, disc 0x82BF5620), a table key (the stock unpersist ends that table,
	/// 0x82BF4CF8), a value — is a defect, logged <c>STOCK-INCOMPATIBLE</c>. One line per save.</item>
	/// <item>LoadScriptSave. A wrapper that throws skipped <c>SetQuestUpdateFunction</c>,
	/// <c>SetGeneralScriptManager</c>, <c>SetAIManager</c>, <c>SetCombatRegister</c> and
	/// <c>SetXPBonusTable</c> and every NPC stood still. The chain is protected; on a failure the core
	/// level runs if it was not reached, and the five setters and the two globals the game's own
	/// function ends with are applied whatever happened (each setter rebinds its refs: TU1
	/// <c>Lua_Global_SetCombatRegister</c> 0x82460050).</item>
	/// <item>A SAVE WITHOUT AI DATA STILL GETS ITS AI. A brain registers itself with <c>AIManager</c> once,
	/// from its component slot 12 (TU1 <c>CECAIBrain_vf12</c> 0x8288F918, the <c>AddEntity</c> ref at
	/// script-system +176), and a combat component with <c>CombatRegister</c> (TU1 <c>CECCombat_vf12</c>
	/// 0x8277A430 → <c>sub_8277C068</c>, the <c>RegisterCombatant</c> ref at +232); each sets its flag
	/// whether or not the ref was set. On a load the refs are zeroed first (<c>sub_8245D498</c>), so
	/// both calls are no-ops by design and the save's <c>AISave</c> restores <c>AIManager.Entities</c> and
	/// <c>AISave.CombatReg</c> (<c>aimanager.lua</c> 251/258). A save without them (its Lua section lost)
	/// left the AI loop empty, and an NPC added back without a <c>CombatInfo</c> throws in
	/// <c>FindBestBehaviourAndGroup</c> and stands brainless; a save taken then wrote the same
	/// emptiness. A load restoring NO entity, or NO combatant, is that state (a real one holds every NPC
	/// of the region), so each creature carrying the component is registered as the game's own
	/// <c>Lua_Debug_ReloadAI</c> (0x82459BF0) does it — combatants with is_reload true (0x82459f10), no
	/// weapons made — and only where the shared world runs, the guard both share
	/// (<c>*(game+140)</c> +52/+54; <c>Refii.world_here</c>). GROUP MINDS go the same way: a group-mind
	/// component restored from a save skips registering its minds (TU1 <c>CECGroupMind_vf11</c>
	/// 0x82896500 tests +0x1C, which <c>CECGroupMind_vf8</c> sets for a restore at 0x828964f4) and
	/// <c>AISave.GroupMindMan</c> replaces the manager. Without it no guard has a
	/// <c>GuardGroupMind</c>, <c>GuardBehaviourGroup</c> (patrol, stand guard, chat) cannot run, and the
	/// guard stands in its last-resort <c>CutsceneSpeakerIdleBehaviourGroup</c>; monks and quest NPCs the
	/// same. A load with no group mind attached to an entity (a real one holds every village's, home's
	/// and guard post's) has every component register its minds (<c>Refii._restore_group_minds</c>, the
	/// step <c>Lua_Debug_ReloadAI</c> runs for component 42).</item>
	/// </list>
	/// </summary>
	public const string TailSource = """
		-- Refii save integrity (Engine_SaveCompatLua.cs): the outermost GetSaveTable / LoadScriptSave.
		if RefiiSaveCore ~= nil and not RefiiSaveCore.guarded then
			local core = RefiiSaveCore
			core.guarded = true

			local function log(text)
				if Refii ~= nil and Refii.log ~= nil then
					Refii.log("[save-compat] " .. text)
				end
			end

			local function loading()
				return PlutoPermanentsLoadTable ~= nil and IsLoadedFromSaveGame ~= nil and IsLoadedFromSaveGame()
			end

			local SC = RefiiSaveCompat

			local function permanent(value, name)
				local hash = FNVHash(name)
				PlutoPermanentsSaveTable[value] = hash
				if SC ~= nil then
					SC.Mark(value, name, hash)
				end
				if loading() and rawget(PlutoPermanentsLoadTable, hash) == nil then
					rawset(PlutoPermanentsLoadTable, hash, value)
				end
			end

			local function name_functions()
				local save = PlutoPermanentsSaveTable
				if save == nil or FNVHash == nil then
					return 0, 0
				end
				local alias = loading()
				local seen, named, aliased = {}, 0, 0
				-- Below our own tables (RefiiSaveCompat holds the stock set, _G among it) and below a table
				-- that is itself a permanent (written by name: nothing in it is written by value), a function
				-- is the game's or reached by a path that is not its own: it is never named, only its old name
				-- answers on a load (a build before this one named some there: Timing.Wait under
				-- RefiiSaveCompat.stock_by_hash.Lua_Globals, which then went into a save as a frame by that name).
				local function visit(t, path, foreign)
					seen[t] = true
					foreign = foreign or t == RefiiSaveCompat or (t ~= Fable2Scripts and t ~= BaseObjects and save[t] ~= nil)
					local keys = {}
					for k, v in pairs(t) do
						local kind = type(v)
						if type(k) == "string" and (kind == "function" or (kind == "table" and not seen[v])) then
							keys[#keys + 1] = k
						end
					end
					table.sort(keys)
					for _, k in ipairs(keys) do
						local v = rawget(t, k)
						local name = path .. "." .. k
						if type(v) == "function" then
							if save[v] == nil and not foreign then
								permanent(v, "RefiiPatch" .. name)
								named = named + 1
							elseif alias then
								local hash = FNVHash("RefiiPatch" .. name)
								if rawget(PlutoPermanentsLoadTable, hash) == nil then
									rawset(PlutoPermanentsLoadTable, hash, v)
									aliased = aliased + 1
								end
							end
						elseif type(v) == "table" and not seen[v] then
							visit(v, name, foreign)
						end
					end
				end
				if type(Fable2Scripts) == "table" then
					visit(Fable2Scripts, "")
				end
				if type(BaseObjects) == "table" then
					visit(BaseObjects, ".BO")
				end
				return named, aliased
			end

			local ok, named, aliased = pcall(name_functions)
			if ok then
				log(named .. " of our functions named for the save" .. (aliased > 0 and (", " .. aliased .. " names answered for a load") or ""))
			else
				log("naming our functions for the save failed: " .. tostring(named))
			end

			local shipped_get
			if PlutoPermanentsSaveTable ~= nil and FNVHash ~= nil then
				local get_hash = FNVHash("Lua_F2S.GetSaveTable")
				for value, hash in pairs(PlutoPermanentsSaveTable) do
					if hash == get_hash then
						shipped_get = value
					end
				end
			end

			-- THE SAVE HOLDS NOTHING OF OURS. Before the table is written: every key that is not the game's
			-- goes to the save's sidecar (RefiiSaveCompat.Write); then the table is walked as Pluto will
			-- walk it (tables: keys, values, metatables; Lua functions: environment, upvalues; threads: each
			-- frame's function and locals) and:
			--   a C function that is not a permanent is named "RefiiCFn.<path>" (by value it ended the game
			--   part-way through the write);
			--   a function of ours a shipped table, a frame's local or an upvalue holds where it replaces a
			--   shipped function is written under the shipped function's hash (RefiiSaveCompat.StockAlias)
			--   and put back after the load where the loaded tables hold that shipped function at its key;
			--   anything else of ours is a DEFECT, logged "STOCK-INCOMPATIBLE": as a frame's function (the
			--   stock load faults, pluto_unpersistthread disc 0x82BF5620), as a table key (the stock
			--   unpersist ends that table there, 0x82BF4CF8), or as a value (a stock game reads nil).
			-- One line per save says which.
			local function audit(root)
				local save = PlutoPermanentsSaveTable
				local result = { cfn = 0, frames = 0, keys = 0, values = 0, aliased = 0 }
				if save == nil or FNVHash == nil or debug == nil or debug.getinfo == nil then
					return result
				end
				if SC ~= nil then
					for value, hash in pairs(SC.ours) do
						save[value] = hash
					end
				end
				local seen, values, parents, keys, count = {}, {}, {}, {}, 0
				local uses, order = {}, {}
				local function path_of(i)
					local parts = {}
					while i > 0 do
						table.insert(parts, 1, keys[i])
						i = parents[i]
					end
					return table.concat(parts, ".")
				end
				local function push(value, parent, key, kind)
					local vt = type(value)
					if vt ~= "table" and vt ~= "function" and vt ~= "thread" and vt ~= "userdata" then
						return
					end
					if save[value] ~= nil then
						if SC ~= nil and SC.IsOurs(value) then
							local list = uses[value]
							if list == nil then
								list = {}
								uses[value] = list
								order[#order + 1] = value
							end
							list[#list + 1] = { kind = kind, parent = parent, key = key }
						end
						return
					end
					if not seen[value] then
						count = count + 1
						values[count], parents[count], keys[count] = value, parent, key
					end
				end
				count = 1
				values[1], parents[1], keys[1] = root, 0, "save"
				local top = 1
				while top <= count do
					local i = top
					top = top + 1
					local v = values[i]
					values[i] = false
					if v and not seen[v] and save[v] == nil then
						seen[v] = true
						local kind = type(v)
						local mt = (kind == "table" or kind == "userdata") and debug.getmetatable(v) or nil
						local special = type(mt) == "table" and type(rawget(mt, "__persist")) == "function"
						if special then
							-- Pluto writes what __persist gives (pluto_persistspecialobject 0x82BF3A98), not the
							-- object, its metatable or the function itself (CTypesSerialiseFunctions.*Persist)
						elseif kind == "table" then
							for a, b in next, v do
								push(a, i, "{}", "k")
								push(b, i, tostring(a), "v")
							end
							push(mt, i, "<mt>", "v")
						elseif kind == "userdata" then
							push(mt, i, "<mt>", "v")
						elseif kind == "function" then
							local info = debug.getinfo(v, "S")
							if info ~= nil and info.what == "C" then
								local path = path_of(i)
								permanent(v, "RefiiCFn." .. path)
								result.cfn = result.cfn + 1
								if result.cfn <= 8 then
									log("a C function in the save at " .. path .. " was not a permanent; it is written by name")
								end
							else
								push(getfenv(v), i, "<env>", "v")
								local u = 1
								while true do
									local name, value = debug.getupvalue(v, u)
									if name == nil then
										break
									end
									push(value, i, "^" .. name, "v")
									u = u + 1
								end
							end
						elseif kind == "thread" then
							local level = 0
							while true do
								local info = debug.getinfo(v, level, "f")
								if info == nil then
									break
								end
								push(info.func, i, "@" .. level, "f")
								local l = 1
								while true do
									local name, value = debug.getlocal(v, level, l)
									if name == nil then
										break
									end
									push(value, i, "@" .. level .. "/" .. name, "v")
									l = l + 1
								end
								level = level + 1
							end
						end
					end
				end

				local function named(value)
					return (SC ~= nil and SC.names[value]) or ("a permanent of ours " .. tostring(save[value]))
				end
				local function where(use)
					return path_of(use.parent) .. "." .. tostring(use.key)
				end
				for _, value in ipairs(order) do
					local frame, key, plain = nil, nil, nil
					for _, use in ipairs(uses[value]) do
						if use.kind == "f" then
							frame = frame or use
						elseif use.kind == "k" then
							key = key or use
						else
							plain = plain or use
						end
					end
					local alias = (frame == nil and key == nil and SC ~= nil) and SC.StockAlias(value) or nil
					if alias ~= nil then
						save[value] = alias
						result.aliased = result.aliased + 1
					else
						local use = frame or key or plain
						local what = frame and "a frame" or (key and "a table key" or "a value")
						if frame then
							result.frames = result.frames + 1
						elseif key then
							result.keys = result.keys + 1
						else
							result.values = result.values + 1
						end
						if result.frames + result.keys + result.values <= 12 then
							log("STOCK-INCOMPATIBLE: " .. named(value) .. " is " .. what .. " at " .. where(use))
						end
					end
				end
				return result
			end

			local outer_get = GetSaveTable
			GetSaveTable = function(...)
				local ok, t = pcall(outer_get, ...)
				if not ok or type(t) ~= "table" then
					log("GetSaveTable failed (" .. tostring(t) .. "); the save is the game's own table without the add-ons'")
					ok, t = pcall(core.get, ...)
					if (not ok or type(t) ~= "table") and shipped_get ~= nil then
						log("the core GetSaveTable failed too (" .. tostring(t) .. "); the shipped one is used")
						ok, t = pcall(shipped_get, ...)
					end
					if not ok then
						error(t, 0)
					end
				end
				local moved_ok, moved, kept = pcall(SC ~= nil and SC.Write or function() return {}, false end, t, log)
				if not moved_ok then
					log("STOCK-INCOMPATIBLE: keeping our keys beside the save failed: " .. tostring(moved))
					for k in pairs(t) do
						if type(k) ~= "string" or not SC.ShippedKeys[k] then
							rawset(t, k, nil)
						end
					end
					moved = {}
				end
				if SC ~= nil and SC.WriteStock ~= nil then
					local stock_ok, stock_err = pcall(SC.WriteStock)
					if not stock_ok then
						log("writing the stock names beside the save failed: " .. tostring(stock_err))
					end
				end
				local checked, found = pcall(audit, t)
				if not checked then
					log("STOCK-INCOMPATIBLE: checking the save before it is written failed: " .. tostring(found))
				else
					if found.cfn > 8 then
						log(found.cfn .. " C functions in the save were named")
					end
					local bad = found.frames + found.keys + found.values
					log((bad == 0 and "the save holds nothing of ours: " or ("STOCK-INCOMPATIBLE save: " .. found.frames .. " frames, "
						.. found.keys .. " keys and " .. found.values .. " values of ours; "))
						.. #moved .. " keys of ours moved to the sidecar" .. (#moved > 0 and (" (" .. table.concat(moved, ", ") .. ")") or "")
						.. (moved_ok and not kept and #moved > 0 and " NOT KEPT (no sidecar here)" or "")
						.. ", " .. found.aliased .. " functions of ours written under their shipped names")
				end
				return t
			end

			local function register_missing(what, ec, registered, register)
				local ok, err = pcall(function()
					local found = SearchTools.GetSearchResults(SearchTools.FilterWithEC(SearchTools.StartNewSearch("creature"), ec))
					local added = 0
					for _, entity in pairs(found) do
						if registered[GetIDFromEntity(entity)] == nil then
							register(entity)
							added = added + 1
						end
					end
					log("the save loaded no " .. what .. "; " .. added .. " of " .. #found .. " registered")
				end)
				if not ok then
					log("registering " .. what .. " failed: " .. tostring(err))
				end
			end

			local function bind(name, fn, value)
				if fn == nil then
					return
				end
				local ok, err = pcall(fn, value)
				if not ok then
					log(name .. " failed: " .. tostring(err))
				end
			end

			-- After a load: our keys back from the sidecar, then our functions back where the save wrote the
			-- shipped one they replace (tables only: a frame's local or an upvalue keeps the shipped one).
			local function put_back(loaded_table)
				if SC == nil then
					return
				end
				SC.Read(loaded_table, log)
				local map = SC.Reapply()
				if next(map) == nil then
					return
				end
				local seen, stack, back = {}, { loaded_table }, 0
				local permanents = PlutoPermanentsSaveTable
				while #stack > 0 do
					local t = stack[#stack]
					stack[#stack] = nil
					if not seen[t] and not (permanents ~= nil and permanents[t] ~= nil) then
						seen[t] = true
						for k, v in next, t do
							local ours = map[v]
							if ours ~= nil and type(k) == "string" and ours[k] ~= nil then
								rawset(t, k, ours[k])
								back = back + 1
							elseif type(v) == "table" then
								stack[#stack + 1] = v
							end
						end
						local mt = debug.getmetatable(t)
						if type(mt) == "table" then
							stack[#stack + 1] = mt
						end
					end
				end
				if back > 0 then
					log(back .. " of our functions put back where the save holds the shipped ones they replace")
				end
			end

			local outer_load = LoadScriptSave
			LoadScriptSave = function(loaded_table)
				if type(loaded_table) == "table" then
					local put_ok, put_err = pcall(put_back, loaded_table)
					if not put_ok then
						log("putting our keys and functions back failed: " .. tostring(put_err))
					end
				end
				core.reached = false
				local ok, err = pcall(outer_load, loaded_table)
				if not ok then
					log("LoadScriptSave failed: " .. tostring(err))
					if not core.reached then
						local core_ok, core_err = pcall(core.load, loaded_table)
						if not core_ok then
							log("the core LoadScriptSave failed too: " .. tostring(core_err))
						end
					end
					bind("SetQuestUpdateFunction", SetQuestUpdateFunction, QuestManager ~= nil and QuestManager.Update or nil)
					bind("SetGeneralScriptManager", SetGeneralScriptManager, GeneralScriptManager)
					bind("SetAIManager", SetAIManager, AIManager)
					bind("SetCombatRegister", SetCombatRegister, CombatRegister)
					bind("SetXPBonusTable", SetXPBonusTable, XPBonusBalance)
					ReadOnlyMetatablesActive = true
					PlutoPermanentsLoadTable = nil
				end
				local world_here = Refii ~= nil and Refii.world_here or nil
				if world_here ~= nil and not world_here() then
					return
				end
				if CombatRegister ~= nil and CombatRegister.PotentialCombatants ~= nil and Combat ~= nil
					and next(CombatRegister.PotentialCombatants) == nil then
					register_missing("combatants", Combat.GetECType(), CombatRegister.PotentialCombatants,
						function(entity) CombatRegister:RegisterCombatant(entity, true) end)
				end
				if AIManager ~= nil and AIManager.Entities ~= nil and Brain ~= nil and next(AIManager.Entities) == nil then
					register_missing("AI entities", Brain.GetECType(), AIManager.Entities,
						function(entity) AIManager:AddEntity(entity) end)
				end
				if GroupMindManager ~= nil and type(GroupMindManager.GroupMinds) == "table"
					and Refii ~= nil and Refii._restore_group_minds ~= nil then
					local attached = 0
					for _, minds in pairs(GroupMindManager.GroupMinds) do
						for _, mind in pairs(minds) do
							if mind.EntityAttachedTo ~= nil then
								attached = attached + 1
							end
						end
					end
					if attached == 0 then
						local restored_ok, restored = pcall(Refii._restore_group_minds)
						log("the save loaded no group minds; " .. tostring(restored) .. " group-mind components registered theirs"
							.. (restored_ok and "" or " (failed)"))
					end
				end
			end

			if PlutoPermanentsSaveTable ~= nil and FNVHash ~= nil then
				permanent(GetSaveTable, "RefiiSaveGuard.GetSaveTable")
				permanent(LoadScriptSave, "RefiiSaveGuard.LoadScriptSave")
			end
		end
		""";

	private static string Build()
	{
		var text = new StringBuilder(StubMoves * 6 + 1024);
		text.Append("-- Refii save compatibility: a permanent the save names and these scripts do not define\n");
		text.Append("-- (Engine_SaveCompatLua.cs). Unpersisting it as nil faults in pluto_unpersistthread; it\n");
		text.Append("-- resolves to RefiiSaveStub instead, whose frame runs off its no-ops and ends the thread.\n");
		text.Append("if PlutoPermanentsLoadTable ~= nil and getmetatable(PlutoPermanentsLoadTable) == nil then\n");
		text.Append("\tlocal function RefiiSaveStub()\n");
		text.Append("\t\tlocal a, b\n");
		for (int pair = 0; pair < StubMoves / 2; pair++)
		{
			text.Append(pair % 16 == 0 ? "\t\t" : " ");
			text.Append("a = b b = a");
			if (pair % 16 == 15)
			{
				text.Append('\n');
			}
		}

		text.Append("\n\tend\n");
		text.Append("\tlocal seen = {}\n");
		text.Append("\tsetmetatable(PlutoPermanentsLoadTable, { __index = function(_, key)\n");
		text.Append("\t\tif type(key) ~= \"userdata\" then\n");
		text.Append("\t\t\treturn nil\n");
		text.Append("\t\tend\n");
		text.Append("\t\tif not seen[key] then\n");
		text.Append("\t\t\tseen[key] = true\n");
		text.Append("\t\t\tif Refii ~= nil and Refii.log ~= nil then\n");
		text.Append("\t\t\t\tRefii.log(\"[save-compat] permanent \" .. (tostring(key):gsub(\"^userdata: \", \"\"))\n");
		text.Append("\t\t\t\t\t.. \" is not defined by these scripts; its saved function is stubbed and its thread ends\")\n");
		text.Append("\t\t\tend\n");
		text.Append("\t\tend\n");
		text.Append("\t\treturn RefiiSaveStub\n");
		text.Append("\tend })\n");
		text.Append("end\n");
		text.Append(CoreMarker);
		return text.ToString();
	}
}
