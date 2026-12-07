namespace Refii.Save;

/// <summary>
/// THE SAVE'S SIDECAR FOR SCRIPT STATE, one text both titles run: everything of ours a save's Lua table
/// would carry goes beside the save instead, into player one's store blob <c>refii.lua.save</c>
/// (<c>refii_blob_refii.lua.save.bin</c> beside <c>refii_player.txt</c>), and comes back into the loaded
/// table before the game's own <c>LoadScriptSave</c> reads it. The save file holds the game's four keys
/// only (Fable 2 and Fable 3 <c>saveloadsystem.lua</c>: <c>GetSaveTable</c> builds QuestSave, AISave,
/// GeneralScriptSave and CameraSave; <c>LoadScriptSave</c> reads them by name).
/// </summary>
/// <remarks>
/// <see cref="Functions"/> is a fragment: it defines its functions on a local <c>S</c> the title's
/// prologue opens (Fable 2: <c>Engine_SaveCompatLua.Prologue</c>; Fable 3: <c>Fable3SaveCompatLua.Prologue</c>).
/// It needs the natives <c>Refii._lua_state_put</c> / <c>_lua_state_get</c> (player one's blob) and, for heroes
/// and functions, the title's optional <c>S.HeroOf</c> / <c>S.Hero</c> / <c>S.names</c> / <c>S.by_name</c>. Every
/// generic-for has two loop variables (Fable 3's <c>pairs</c> runs a one-variable loop zero times).
/// </remarks>
public static class Engine_SaveSidecarLua
{
	/// <summary>The sidecar's functions, on the title prologue's local <c>S</c>.</summary>
	public const string Functions = """
			-- A string as a Lua literal: every control character, quote and backslash as a decimal escape
			-- (Fable 3's string.format has no quoting conversion: its format pattern is "[cdEefgGiouxXsc]", TU3
			-- luaopen_string sub_822C34D0 at 0x822c3518).
			function S.Quote(text)
				return '"' .. (string.gsub(text, '[%c"\\]', function(c) return string.format("\\%03d", string.byte(c)) end)) .. '"'
			end

			-- THE SIDECAR. A save's own table holds the game's four keys only (saveloadsystem.lua:81
			-- GetSaveTable builds them; :91 LoadScriptSave reads them by name); every other key the save
			-- chain adds (RefiiCoop, RefiiDecorate, RefiiMods, a mod's own) is kept in player one's store as
			-- the blob "refii.lua.save" (refii_blob_refii.lua.save.bin beside refii_player.txt), written with
			-- the save's other files after the package write and read before the guest unpersists the save
			-- (player_state_hooks.cpp rex_lhSaveManager_LoadFromDevice). Values that are objects of the save
			-- (threads, entities, tables of the shipped part) are written as their path in the save table;
			-- the heroes by player; our functions by name. Each entry carries the save's shape (S.Index);
			-- the last three are kept, and an entry whose values are objects of the save is used only for the
			-- save of the same shape (S.SameShape) (a fail-quest restart's older save, a save a stock game wrote since).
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

			-- Two shapes are the same save when their tables, threads and pairs agree. The userdata count is not
			-- compared: Fable 3's writer persists a userdata with __persist once per reference and never registers
			-- it (TU3 0x822CE1C4..0x822CE214, disc 0x822CFC7C..0x822CFCCC), so the load makes one userdata per reference.
			local function shape_key(shape)
				if type(shape) ~= "string" then
					return nil
				end
				local t, h, _, p = string.match(shape, "^(%d+)/(%d+)/(%d+)/(%d+)$")
				if t == nil then
					return shape
				end
				return t .. "/" .. h .. "/" .. p
			end

			function S.SameShape(a, b)
				local ka = shape_key(a)
				return ka ~= nil and ka == shape_key(b)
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
					return S.Quote(value)
				end
				local path = paths[value]
				if path ~= nil then
					refs.n = refs.n + 1
					local parts = {}
					for i, tk in ipairs(path) do
						parts[i] = S.Quote(tk)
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
						return "{f=" .. S.Quote(name) .. "}"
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
				for k, _ in pairs(moved) do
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
					parts[#parts + 1] = "{k=" .. S.Quote(tostring(k)) .. ",bound=" .. tostring(refs.n > before)
						.. ",v=" .. text .. "}"
				end
				local entries = { "{shape=" .. S.Quote(shape) .. ",keys={" .. table.concat(parts, ",") .. "}}" }
				for _, old in ipairs(read_blob()) do
					if #entries < 3 and type(old) == "table" and not S.SameShape(old.shape, shape) and old.text ~= nil then
						entries[#entries + 1] = old.text
					end
				end
				-- each entry keeps its own text, so the next save can keep it as it is
				local out = {}
				for i, e in ipairs(entries) do
					out[i] = "(function() local e = " .. e .. " e.text = " .. S.Quote(e) .. " return e end)()"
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
					if type(e) == "table" and S.SameShape(e.shape, shape) then
						exact = e
						break
					end
				end
				local newest = entries[1]
				local restored, dropped = 0, 0
				local seen = {}
				for pass = 1, 2 do
					local e = exact
					if pass == 2 then
						e = newest
					end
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
						" (none of its " .. #entries .. " entries is this save's, " .. shape .. ": what holds threads of the save is left out)")
						.. (dropped > 0 and (", " .. dropped .. " values not found again") or ""))
				end
				return restored
			end

		""";
}
