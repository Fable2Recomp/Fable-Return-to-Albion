---
name: refii-live-lua
description: >-
  Use this skill when executing live Lua scripts against an active Refii game session via
  refii-live or tools/refii_mcp/channel.py (for example enabling God Mode, spawning enemies
  or entities, manipulating health/AI/positions, probing Lua state with assert, or building
  live reproduction harnesses).
---

# Executing Live Game Lua via `refii-live`

This skill documents how to run Lua 5.1 chunks inside an active, running Refii game session's game VM (`Game+0xAC` via `RunGameLua`) for debugging, live reproduction, entity inspection, and temporary state manipulation.

For general channel usage (CVars, memory peeking, screenshots, metrics), see the [`refii-live-mcp`](../refii-live-mcp/SKILL.md) skill.

---

## 1. Routing Rule: Always Target the Game Lua VM (`@game `)

The legacy GUI Lua VM (`debug-lua:`) is **cut** in Refii. Sending raw Lua without the game prefix returns:
`"the guest's GUI Lua is cut — use debug-gamelua"`.

Always route live scripts into the **game VM** using one of these three entry points:

1. **MCP `refii_lua` tool**:
   Prefix `chunk` with the exact literal `"@game "` (**must be a single space** after `@game`, never `@game\n`, matching `GameDebugServer.cs`):
   ```text
   @game Debug.SetHeroGodMode(true)
   ```
2. **MCP `refii_action` tool**:
   Post `"debug-gamelua:<lua source>"` directly to the guest tick queue.
3. **Python `tools/refii_mcp/channel.py`**:
   Send `ask({"op": "lua", "chunk": "@game " + code})` and poll `ask({"op": "call-result"})` until `seq > seqBefore`.

### Return Values & Probing State
- `call-result` reports **one boolean result bit**:
  - `r3: "1"` (`"ok"`) when the chunk compiled and ran without error.
  - `r3: "0"` (`"error, false assertion, or no game VM"`) when compilation fails, a runtime error occurs, `assert(...)` evaluates false/nil, or no game VM is active yet.
- Use `assert(...)` to probe values or predicates back out of the game VM:
  ```lua
  assert(QuestManager.HeroEntity ~= nil)
  ```
- Combine Lua writes with structured `refii-live` inspection calls (`entities`, `entity`, `charcensus`, `peek`, `metrics`, `shot`) to inspect guest addresses, skeleton/skin trees, and render state before and after the script runs.
- **Chunk size**: Chunks up to `0x3B0` (944 bytes) execute directly on the PPC stack frame; larger chunks allocate a temporary guest buffer (`CallLhMalloc`) for the duration of the call.

---

## 2. Windows PowerShell Execution Pattern

On Windows PowerShell, `python -c "..."` often mangles nested quotes in Lua strings. Pass the script through a **single-quoted PowerShell here-string** piped into Python instead:

```powershell
@'
import sys, time
sys.path.insert(0, "tools")
from refii_mcp.channel import ask

chunk = """@game local h = QuestManager.HeroEntity
if h then
  local p = h:GetPosition()
  Debug.CreateEntityAtPosition("CreatureBalverine", "RefiiTestBalv1", CVector3(p:GetX() + 3, p:GetY() + 2, p:GetZ()))
end"""

posted = ask({"op": "lua", "chunk": chunk})
print("posted:", posted)
if posted.get("ok"):
    before = posted.get("seqBefore", 0)
    deadline = time.monotonic() + 10.0
    while time.monotonic() < deadline:
        time.sleep(0.2)
        res = ask({"op": "call-result"})
        if res.get("ok") and res.get("seq", 0) > before:
            print("result:", res)
            break
'@ | python -
```

---

## 3. Common Live Debugging Recipes

### Hero God Mode
```lua
-- Enable
@game Debug.SetHeroGodMode(true)

-- Disable
@game Debug.SetHeroGodMode(false)
```

### Spawn Entities Near the Hero
```lua
@game local h = QuestManager.HeroEntity
if h then
  local p = h:GetPosition()
  Debug.CreateEntityAtPosition("CreatureBalverine", "RefiiTestBalv1", CVector3(p:GetX() + 3.0, p:GetY() + 2.0, p:GetZ()))
end
```
Other commonly spawned Fable 2 test definitions include `"CreatureLuciensGuard"`, `"CreatureBandit"`, `"CreatureHobbe"`.

### Act on an Entity by Live Guest Address
Once `entities` or `charcensus` gives you a hex guest pointer (e.g. `0x429F4750`), resolve it directly with `Refii.entity(addr)` rather than fragile name lookups:
```lua
@game local e = Refii.entity(0x429F4750)
if e and e:IsAlive() then
  Health.SetCantDie(e, true)
  Health.Modify(e, 500, e)
end
```

### Interrupt Actions or Remove a Spawned Entity
```lua
-- Cancel scripted/queued actions
@game local e = Refii.entity(0x429F4750); if e then Action.FinishScriptedActions(e) end

-- Finish all active actions
@game local e = Refii.entity(0x429F4750); if e then Action.FinishAllActions(e) end

-- Despawn / destroy a temporary test entity
@game local e = Refii.entity(0x429F4750); if e and e:IsAlive() then e:Destroy() end
```

### Resolve Player 1 / Player 2 Hero Entity
```lua
@game local h1 = Refii.entity(Refii.player_hero(1)); assert(h1 ~= nil and h1:IsAlive())
```

---

## 4. Discovering Shipped Natives & `Refii.*` Helpers

- **Shipped Fable 2 TU1 Lua API (3,602 natives across 234 tables)**:
  Inspect `Godot/modding_tools/game_lua_api.tsv` (columns: `table`, `name`, `address`):
  ```powershell
  Select-String -Path Godot\modding_tools\game_lua_api.tsv -Pattern "Debug|Health|Action|Creature|Combat"
  ```
- **Refii runtime Lua helpers (`Refii.*`)**:
  See `Godot/src/Engine/mods/Engine_ModLua.cs` and `Fable2/src/vfs/src/hooks/mod_api.cpp` (e.g., `Refii.entity(addr)`, `Refii.player_hero(player)`, `Refii.now()`, `Refii.after(seconds, fn, key)`, `Refii.on(event, fn)`).

---

## 5. Safety & Cleanup Checklist

1. Verify channel connectivity first (`ping` / `ask({"op": "ping"})`) so a stale handshake isn't confused for a live session.
2. Prefix spawned entities with a recognizable name such as `RefiiTest*` and destroy temporary spawns (`e:Destroy()`) or tell the user clearly if God Mode or spawned NPCs remain active.
3. Wrap optional state probes in `if ... then ... end` or `assert(...)` because any unhandled Lua error only sets `r3 = 0` without returning a stack trace over `call-result`.
