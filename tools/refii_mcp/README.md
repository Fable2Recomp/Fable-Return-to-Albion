# refii-live MCP server

`python3 tools/refii_mcp/__main__.py`, registered in `.mcp.json` as `refii-live`. It asks the running game over its
loopback debug channel (on only with `REFII_DEBUG_PORT=1` or the `debug_channel` cvar), found through the handshake
file the game publishes. The tool list is read when Claude Code starts, so a new tool or parameter needs a restart.

Tests (no game needed): run each `tests/test_*.py` as a script, for example
`TMPDIR=<a folder on /home> python3 -I tools/refii_mcp/tests/test_batch1.py`.

## Two instances: `instance`

Every tool takes an optional `instance`:

- left out: the handshake the server always read (`REFII_DEBUG_HANDSHAKE`, else `~/.cache/refii-scratch/refii-debug.json`);
- `main` / `1`: the same file. It is refused if the live game it names runs from the twin package;
- `twin` / `2`: the first live handshake among `REFII_DEBUG_HANDSHAKE_TWIN`, `~/.cache/refii-scratch/refii-debug-twin.json`
  and the game lane's `d3d12heap/int7/twin-debug.json` / `d3d12heap/twin1/twin-debug.json` whose game runs from the
  `… P2` package.

A twin has to be launched with its own `REFII_DEBUG_HANDSHAKE` (the game itself knows only that variable). The reply
names the handshake that answered (`instance`), and `refii_ping` adds the game's `package`.

## Logs from a point: `since` cursors

Every `refii_log` / `refii_guestlog` reply now carries `cursor`. If you pass it back as `since`, you get only the
complete lines written after it, plus the next cursor. It is read from the files, so it still works after the run has
exited, and it follows the guest log's rotation by inode. With `since`, `lines` caps the reply (default 200, the last
lines; `dropped` counts the rest) and `match` filters case-insensitively.

## Waiting

- `refii_wait for=guestlog match=<text> [since=<cursor>]` waits for a NEW guest-log line containing the text. Take
  the cursor before the action, so a line written in between still counts. The reply gives the line(s) and the cursor
  after them. `for=log` (godot.log) is still answered by the game.
- `refii_expect until=true [timeout=30] [interval=0.5]` re-runs its checks until all pass, then reports `rounds` and
  `elapsed`; on a timeout it gives `timedOut` with the last values seen. Any channel op works as a check's `op`,
  including `hud`.

## Game Lua with a value: `refii_eval`

`refii_eval expr="Refii.health(1)"` or `chunk="local p = Refii.player_hero(1) return Refii.health(p)"`. It posts
`debug-gamelua:` wrapped in `pcall`, and the values come back through `Refii.log` as guest-log lines carrying a
marker unique to the call: numbered pieces `[refii-eval-<pid>-<n>-<hex> #i] <180 bytes>|`, then
`[refii-eval-…] ok|error <pieces>`. The pieces exist because Fable 2's `Refii.log` copies at most 255 bytes. Values
are `tostring`'d: strings quoted, tables one level deep. With `json=true` the first value comes back as JSON (nested
tables; keys exactly 1..n make an array). The chunk has its side effects. Do not evaluate a chunk that waits for the
player (a question box): use `refii_action debug-gamelua:` for those. Fable 3 numbers are float32.

The wrapper is run in a real Lua 5.1 by the tests when `lupa` is importable (skipped otherwise).

## Playing: `refii_world`, `refii_walk`, `refii_target`, `refii_combat`, `refii_express`, `refii_prompts`

All but `refii_prompts` are game Lua through `refii_eval` (no game build), calling the game's own natives and shipped
Lua functions. The research behind each call is in `d3d12heap/research/playctl/` (`world/`, `act/`, `open_f2/`,
`open_f3/`). Every tool takes `player` (1 or 2); player one is `GetPlayerHero()` / `GetLocalHero()`.

- `refii_world`: the hero (pos, facing, hp, gold, combat, UI, cutscene), the primary quest (Fable 3: its objective tag
  and level keys), the golden trail's end, the current target, and nearby creatures and objects from the game's own
  `SearchTools` (never `Refii.near` or the entity feed: those walk containers). Each thing has its distance, bearing
  from the camera forward and the stick (lx, ly) that points at it: ly along the camera forward, lx along
  right = (fy, −fx), the guest's own stick rotation.
- `refii_walk`: the interactive cutscenes' hero walk — `Player.StartScriptControlMode`, `Navigation.MoveToPosition`,
  wait while `IsPathfinding`, then `ResetNavigationConstraints` + `StopScriptControlMode`. Every way out of a wait
  releases the hero; `do=status` lists walks still holding one.
- `refii_target`: `Targeting.GetTarget` (what A acts on); `set` by handle or name with the shipped
  `SetTarget` + `SetForceSoftTargetLock(true)`; `clear`.
- `refii_combat`: one action through the channel's `hold` op (a lease on the player's pad) / `Refii.tap`, holds
  ended by the game's own state (`Combat.IsChargingFlourishAttack`, `SpellManager.GetCurrentChargingSlotIdx`), always
  let go; before/after snapshots of the target. A lease lapses 3 s after its last renewal (`lock`: after `hold` s,
  default 10, at most 60) and lets go the moment a person uses that player's own pad or keyboard.
- `refii_express`: `Refii.expressions` / `perform_expression` / `release_expression`.
- `refii_prompts`: the channel's `worldicons` op (the stated world-icon table): prompt kind, title, entity, anchor.

## Fable 3

`ping` and the handshake name the `title`. On Fable 3, `refii_state` and the `world` / `screen` / `gameplay` waits read
`RefiiHostIsInGame` and the GUI screen stated while its GUI pause mode is on top; `refii_frontend` and the `frontend` /
`frontend-armed` waits read the "Press START" splash; `refii_rows` lists the rows of the Godot list screens up now and
`refii_menu event` picks one the player's way; `refii_hud` and `refii_elements` answer from the `f3ui` op. The pump's
own verb names are in `refii_action`'s description.

## HUD: `refii_hud`

This exposes the channel's `hud` op: built pieces matching `match` (id, visible, position, scale, text bounds, texts,
tracks), the stated health meters, the spell-assign state and the guest meter. Today that is ONE view, positions are
the HUD canvas's 3D coordinates (not window pixels), and it has no mod pieces, badges, wheels or boxes. Reading it
resets the HUD walk's timing counters.

## Cheaper shots: `refii_shot`

- `region=[x, y, w, h]` (window pixels) or `player=1|2` (that player's half of a local split, from the game's own
  `coopScreen` state; the whole window when not split).
- `scale` (0.05..1) and `quality` (JPEG, 10..95).

With any of these, the tool writes a `…-crop.jpg` beside the full PNG (`crop`, `box`, `size`), and the inline image is
the crop. `keep_full=false` deletes the PNG.
