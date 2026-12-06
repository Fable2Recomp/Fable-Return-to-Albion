---
name: refii-test
description: Play and check Refii (Fable 2) and Refiii (Fable 3) through the refii-live MCP — launch, reach the world, find your way, walk, interact, fight, and check a result. Use whenever a change must be seen working in the running game, or a session has to drive either title.
---

# Driving Refii / Refiii through refii-live

The refii-live tools ask THE running game over its debug channel (found by the handshake file, never a fixed port).
Tool reference: each tool's own description (`tools/refii_mcp/tools/*.py`); `tools/refii_mcp/README.md` covers the
channel and the play tools.

## Rules that hold every time

- Launch ONLY through the launcher, with `REFII_AUTO_LAUNCH=1` (it clicks Play) and `REFII_DEBUG_PORT=1` (the
  channel). Never a CLI game launch, never AUTO_START / AUTO_TOUR / FAKE_STICK scripts: the MCP drives, one deliberate
  call at a time. Close any running game first, without asking.
- No hero teleports for setup. Walk (`refii_walk`) or load a save.
- Saves: back them up before anything that saves; restore and verify (md5) after.
- A tool list change needs a Claude Code restart; until then a new op is reachable with
  `python3 tools/refii_debug.py <op> [key=value ...]`.
- Report what the game says, including when it contradicts the change.

## 1. Is it up, and which game

`refii_ping` → `title` (Fable2 / Fable3), `guest` up, pid, boot. A reply with `restarted` means earlier shots and
state belong to another run. Stale handshake = the run is gone.

## 2. Reach the world

- Fable 2: `refii_wait for=frontend-armed`, then `refii_press a` (title → menu; wait ~5 s before the next press),
  then the menu rows (`refii_frontend` cursor) or `refii_action "LoadSave:N"` / `"New Game"`. Confirm a save card
  with ONE `a`.
- Fable 3: `refii_wait for=frontend-armed` (the "Press START" splash pulsing), then `refii_press start`. There is no
  LoadSave / New Game verb on Fable 3 yet (`~/.cache/refii-scratch/d3d12heap/research/playctl/f3load/SHEET.md` has the traced lever).
- Then `refii_wait for=world`, and `refii_wait for=gameplay` before driving.

## 3. Where am I, what next

`refii_world` (player 1 or 2): position, hp, gold, quest (+ Fable 3 objective), the golden trail's end with its
distance and bearing, the current target (what A would act on), nearby creatures (foe, alive, hp) and objects
(doors, chests and their open state, sale signs, exits, shopkeepers). `refii_prompts` shows the "A: Open / Talk"
prompts the guest has up, with their entity. `refii_shot` (with `player=`/`region=` for cheap looks) to see it.

## 4. Get somewhere

- `refii_walk trail=true` follows the golden trail; `refii_walk entity=<id>` walks to a thing from `refii_world`;
  `x/y/z` (guest axes, z up) for a point. It is the game's own cutscene walk on its pathfinder; the pad is off while
  it holds the hero and is ALWAYS given back. `refii_walk do=status` must be empty when you hand control back.
- Short hops by stick: `refii_press lx=<..> ly=<..> frames=15` with the `stick` that `refii_world` gives for the
  target (ly along the camera forward, lx along right = (fy, −fx), the guest's own rotation). Fable 3 straightens a
  run past 0.8 forward: keep |stick| ≤ 0.8 to steer.

## 5. Interact

Face it or walk up, then `refii_target` (get) — `within: true` means A reaches it. If the pick is ambiguous (a stall
and its sale sign), `refii_target do=set name=<part>` then `do=clear` after. Press `refii_press a`. Check the outcome
with `refii_eval` (`Chest.IsOpen(t)`, `Door.IsOpen(t)`) or the screen (`refii_state`, `refii_rows`).
Expressions: `refii_express` list / perform / release.

## 6. Fight

`refii_combat action=lock`, then `strike` / `flourish` / `block` / `aim` / `cast level=N`; each reply has the
target's hp before and after and whether this hero hit it last. `refii_combat action=release` lets go of anything held.
A lock holds LT for `hold` seconds (default 10, at most 60): call `lock` again to keep it. Every hold the channel
makes lets go by itself, and the moment the person at the machine uses that player's pad or keyboard.
Fable 2 picks the spell first with `refii_action SpellAssign:<slot>:<spell>`.

## 7. Menus

- Fable 2: `refii_rows` → `refii_menu verb=event name=<row>` (a player's A on that visible row; open a folder first).
  B at a book's top level exits the whole pause menu. `refii_press` 8 frames repeats three rows; 2 frames steps one.
- Fable 3: `refii_rows` lists the Godot list screens' rows; `refii_menu verb=event name=<row>` walks the guest's
  cursor there and presses A. Boxes and Options take Fable 3's own pump verbs (`refii_action` description).

## 8. Check

`refii_expect until=true checks=[...]` instead of sleeps; `refii_wait for=guestlog match=<text> since=<cursor>` (take
the cursor BEFORE the action); `refii_log` / `refii_guestlog` with `since`. `refii_eval json=true chunk=...` for any
value the game's natives state.

## Known traps

- Drop-in is refused under the pause book. The real pad can drop out (window focus: unfocused publishes a neutral pad).
- Fable 2's Subtitles option reverts without a save.
- Unproven in a run (say so if you rely on them): `refii_walk` on player two's hero; Fable 3 A-tap during a walk can
  reach the roll; `Breadcrumber.GetTargetPosition` equals the drawn trail end; `SearchTools` radius in metres.
