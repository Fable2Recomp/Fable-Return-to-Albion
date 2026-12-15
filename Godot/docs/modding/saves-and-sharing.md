# Saves, sharing and co-op sync

How a mod travels to players, how two co-op players agree on their mods, and how a mod's items are
kept with a save without breaking it.

## Contents

- [Sharing a mod](#sharing-a-mod)
- [Installing a mod](#installing-a-mod)
- [Co-op: the same mods on both sides](#co-op-the-same-mods-on-both-sides)
- [Mod sync in co-op](#mod-sync-in-co-op)
  - [What the joiner does with the host's set](#what-the-joiner-does-with-the-hosts-set)
  - [Consent and the transfer](#consent-and-the-transfer)
  - [Archon's Toolbox mods](#archons-toolbox-mods)
- [Mods and saves](#mods-and-saves)
  - [The save's layers](#the-saves-layers)
  - [When a save is stamped](#when-a-save-is-stamped)
  - [When a save is loaded](#when-a-save-is-loaded)
  - [Co-op: player two's and a joiner's items](#co-op-player-twos-and-a-joiners-items)
  - [On an Xbox 360 or in Xenia](#on-an-xbox-360-or-in-xenia)
  - [What is not kept yet](#what-is-not-kept-yet)
  - [For a mod author](#for-a-mod-author)
  - [Snapshots: a quicksave and a quickload](#snapshots-a-quicksave-and-a-quickload)

## Sharing a mod

A mod travels as one `.f2mod`. Players need no dev setup to install one.

The Studio dock's ☰ menu has **📦 Share package…**: choose a folder and the active mod is written
there as `<mod>.f2mod` (a compacted copy of its package), checked by the same rules the launcher's
installer applies. From a script: `RefiiModApi.SharePackage(folder)`, empty on success, otherwise
the reason. **The file name is the install name**: it is what `loadorder.toml` and other mods'
`requires` call the mod, so keep it when you upload.

## Installing a mod

In the launcher's **Mods** tab, **Install from file…** picks a `.f2mod`; **Install from URL…**
downloads an https link with progress. Before anything is installed the player sees the title,
version, whether it replaces an installed mod, the unmet `requires`, and — for a package with
`native/*.cpp` — that it is a **hard mod** whose native code is compiled into the game on their
machine. The package is copied into `assets/mods/` (a same-named one is kept as
`<name>.f2mod.bak`) and added to the load order **disabled**; the player ticks it to turn it on, and
a hard mod also asks for consent to its exact native sources.

Refused: not a `.f2mod`; over 2 GB; an entry with an absolute path, a drive, `.`/`..` or a control
character in its path, or whose bytes lie outside the file; a name that is not letters, digits,
spaces, `_ - .`; a link that is not https, or that redirects more than 5 times or to anything but
https.

## Co-op: the same mods on both sides

Two co-op players run the same mods. A damage multiplier on one side only is a desync, not a
feature, so a mismatch is never played through.

- **What counts**: every enabled mod, in load order, by name, version and the SHA-256 of its
  `.f2mod` bytes, plus the mod API version. Mods that only change visuals count too: any package
  can carry Lua. Two builds of "0.1.0" with different bytes are different mods, and the same mods
  in a different order are a different set.
- **When**: both games restate their set twice a second, and compare as soon as a peer is in the
  session. A mismatch the [mod sync](#mod-sync-in-co-op) cannot settle is refused on BOTH
  machines, and the difference is written on the multiplayer page — "joiner lacks Souls Combat
  0.1.0; host lacks My Mod 1.2".

A new version of your mod is a different mod to a player who has the old one. Tell co-op players
to update together, or let mod sync hand it across.

## Mod sync in co-op

A joiner whose mods differ from the host's is offered the host's: **the host's enabled set, in the
host's order, is the session's** — for the session only.

### What the joiner does with the host's set

| The host's mod is… | The joiner… |
|---|---|
| installed here with the same package bytes (enabled or not) | uses its own copy as-is |
| received from this host in an earlier session | uses the cached copy |
| not on this machine, and data + Lua only | **downloads** it from the host's machine |
| a **hard mod** (anything under `native/`) | cannot take it on: native code is compiled into the game at launch. The join is refused; install it, enable it and relaunch |

- The joiner's own enabled mods the host does not run are **suspended** for the session; one the
  host runs in another version is replaced by the host's. A host with no mods suspends all of the
  joiner's. A joiner's own hard mod the host does not run cannot be suspended, so that join is
  refused too.
- The host never adopts anything: its set wins whichever side has more.
- The joiner's `loadorder.toml`, settings and mods folder are never written. On every session end
  — leave, kick, a lost connection — the joiner's own mods are remounted and their Lua run again.
  Pins are not synced.
- Applying the session set is a live remount with the mods' Lua run again, so Lua, textures, text,
  HUD, templates, FX, settings, input and the databases take effect at once; models and save
  layers were read at boot (see [Live iteration](live-iteration.md)).

### Consent and the transfer

**Consent, once per join, before any byte.** The joiner is asked in the game's own box, naming
every mod to be downloaded with its version and size, the ones used as-is, replaced and suspended,
and stating plainly that mods contain scripts that run inside the game and come from the host's
machine. **Accept** proceeds; **Decline** leaves the session. While a package is received the box
shows progress ("Receiving Souls Combat 0.1.0 from Curious Cat… 2.1 MB / 5.3 MB (mod 1 of 2)"); the
host is told "Your partner is receiving your mods." and, once the sets agree, "Your partner is
running your mods."

**The transfer.** Packages cross on Refii's own reliable stream, one at a time, in 64 KB chunks.
The joiner verifies each package's SHA-256 against the one the host stated before keeping it. A
session may download **64 MB in all** (a plan over it is refused up front and says so). A stream
that fails to open in 30 s, or goes quiet for 60 s, fails the sync and the session is refused; so
does a joiner that has not finished in 15 minutes.

**Where the packages go**: `user://mods-sync/<sha256>.f2mod` — keyed by hash, never the player's
mods folder, never shared on. They are reused the next time the same host's set names them, and
the oldest are evicted past 256 MB.

### Archon's Toolbox mods

Mods running under Archon's Toolbox (the Lua mod manager that patches `gamescripts_r.bnk` and
writes loose scripts under `data/scripts/`) are stated after the player's own mods as
`archon:<NameID>` entries and count in the comparison. They are never synced: loose files in the
game data and a byte-patched script bank are not a package Refii can send. The same mod against
the same bank on both sides is agreed on; anything else blocks the join with the reason — the
joiner lacks it ("install it with Archon's Toolbox, enable it and relaunch"), has it against
another bank ("your copy differs from the host's"), or runs one the host does not ("disable it in
Archon's Toolbox and relaunch").

## Mods and saves

A save made under mods stays a save the unmodded game can read, apart from the cases under
[What is not kept yet](#what-is-not-kept-yet). A mod's items are kept out of the game's own files
and stored in Refii's files beside the save. A mod's player values live in the player store beside
the save, and `RefiiModSave` is in the save's Lua table. Refii stamps every save with the mod set
it was written under. Before a save made with mods that are now missing loads, it tells the player.
It holds those mods' items and player values beside the save until the mods are enabled again.

### The save's layers

A save is the folder `user_data_root/<xuid>/4D5307F1/00000001/<name>/` — Xenia's content layout —
holding the game's seven files in the console's own format. Refii's own files beside them form
layers that apply only when present; the game reads none of them.

| Layer | File(s) | Present | Holds |
|---|---|---|---|
| base | the game's seven files | always | the save, as a 360 or Xenia reads it, with no mod item in it apart from the cases under [What is not kept yet](#what-is-not-kept-yet) |
| `refii` | `refii_save.json` → `"refii"`; `refii_player.txt`, `refii_blob_*.bin` | a save written by Refii | the build, when, the player store's saved values, and the mod items kept out of the game's files: `refii_blob_refii.mods.main.bin` and `refii_blob_refii.mods.failquest.bin` for the world, `refii_blob_refii.hero.mods.bin` and `refii_blob_refii.hero.mods.failquest.bin` for the hero (the second of each pair goes with the game's fail-quest save). Player two's hero has `refii_blob_refii.hero.mods.bin` only, kept with player two's own save; there is no fail-quest file for player two |
| `mods` | `refii_save.json` → `"mods"` | a save written under at least one mod, or holding something for one | the stamp and what is held |
| `archon` | `refii_save.json` → `"archon"` | a save written with Archon's Toolbox installed | the toolbox's bank hash, runner version and enabled mods |

`refii_save.json`, schema `refii-save/1`:

```json
{
  "schema": "refii-save/1",
  "refii": { "build": "2", "written": "2026-10-22T20:14:03Z",
             "player_state": ["refii_player.txt", "refii_blob_*.bin"] },
  "mods": {
    "api": 2, "digest": "5c1e…",
    "set": [
      { "name": "souls_combat", "title": "Souls Combat", "version": "0.1.0", "sha256": "…",
        "order": 0, "native": false, "session": false,
        "records": ["0x3A1F0C22"], "keys": ["souls_combat."] }
    ],
    "held": {
      "fancy_hats": { "title": "Fancy Hats", "version": "1.2",
                      "inventory": [ { "n": "InventoryItem", "c": [ … ] } ],
                      "worn": [ { "record": "0x7B2…", "modifier": { "n": "Modifier", "c": [ … ] } } ],
                      "melee": "0x00000000", "ranged": "0x00000000",
                      "player": { "1": { "fancy_hats.polish": "3" } } }
    }
  }
}
```

- `set` is the stamp: every enabled mod when the save was written, in load order, by name, title,
  version and package SHA-256 (the same identity co-op compares), with `native` (a hard mod),
  `session` (applied for a co-op session only: it never fuses, and its absence raises no box),
  `records` (the GDB record ids the mod's patch ADDS) and `keys` (the save-key prefixes the mod
  owns: its name and a dot).
- `held` is what is kept for a missing mod in the JSON: the player store's lines under its
  prefixes (held at a load, put back when the mod is enabled again). Its item lists — `inventory`,
  `worn`, `melee`, `ranged` and `entities`, and the same lists under `failquestsave` — are only in
  saves an earlier Refii build wrote; they stay as they are and are never dropped. Mod items in
  saves written now are in the `refii_blob_*.bin` files above.
- Archon's Toolbox mods are listed on the "Mods in this save" page under their own heading, and
  nothing of theirs is filtered: their state lives inside the save's script table, which cannot be
  cut apart safely, so it stays verbatim and the toolbox's own runner deals with a missing mod.

### When a save is stamped

When the game writes a save — manual, autosave, checkpoint — every item made from a record your
patch adds is left out of what it writes:

- the item in the hero's inventory, a chest's, a shop's, another character's or the dog's;
- the item when it is worn;
- the weapon set's memory of the last melee, ranged, secondary and disarmed weapon, when that
  weapon is your item. The game saves "no last weapon" there instead.

Nothing is taken from the running game. The items stay where they were, and the game writes its
files as if they had never been given. What was left out — each item's record and how many — is
kept in the `refii_blob_*.bin` files beside the save. Player two's and an online joiner's saves
follow the same rule for their own hero; see
[Co-op: player two's and a joiner's items](#co-op-player-twos-and-a-joiners-items).

The sidecar is then written: the running set, the `refii` layer, and everything held. A mod the
save never saw is safe to add: no box, and the next save stamps it.

### When a save is loaded

The front end's own start (the `start_game` event) runs the check before the game reads anything.
Presence is by NAME: a mod present at another version is not missing.

- Same set, or only additions or version changes: the save loads as it is.
- Mods in the stamp not enabled now (session mods excepted): the start is held, and a box names
  them and says that what they left in the save is kept with it and comes back when the mod is
  enabled again. **Continue** holds the missing mods' player-store keys beside the save and starts
  it; **Cancel** leaves the front end on the save list.
- Held keys of a mod enabled again are put back into the player store before the game reads the save.

The game reads its own files, which hold none of your items. As each character, chest or shop is
built, Refii gives its kept items back through the game's own "add one item" call and wears again
what was worn. A give-back is not a pickup: no `item_added` event is raised for it. Wearing a kept
item again is the game's own "wear" call, so `clothing_worn` IS raised for each item worn again.
Do not cancel it while a save loads: a cancelled one leaves the item in the inventory, not worn,
and the next save keeps it that way.

- **Your mod is enabled:** the items come back where they were.
- **A weapon of yours that player one's hero carried** goes back on the hero once the game has
  set up every character of the loaded level: the game's own "equip weapon" call puts it in its
  sheath slot, and if it was drawn it is moved into the hand, as the game does for its own weapons.
  That equip raises `weapon_equipped` once for it and plays the game's draw shimmer. Player two's
  hero gets its carried weapon back the same way, once the game has made that hero when player two
  joins. Online, the joiner's weapon goes to the co-op kit as the joiner's pick, and the host puts
  it in its sheath slot. A weapon that cannot be put back is kept for that hero's next save. An
  older Refii build reading the save gives the item back to the inventory, not to the slot.
- **Your mod is missing:** its items are not given, and stay kept beside the save, with the slot a
  carried weapon was in. The next save carries them again, and they come back on the first load
  with the mod enabled.
- **An item the game cannot make** (for example, your patch no longer adds that record): it is
  kept the same way, never dropped.
- **Your mod is switched off while the game runs:** its items are still in the world, and they are
  still left out of every save for as long as the game keeps running.

Once the save's Lua table is loaded (`save_loaded`), the missing mods' `RefiiModSave` keys are
dropped. Player two's kit read off a save leaves a missing mod's records out; online, a joiner's
own save is checked on the joiner's machine.

### Co-op: player two's and a joiner's items

The second hero follows the same rule as player one's: its mod items are kept out of the game's
files and kept in Refii's own file beside that player's save.

- **Couch co-op.** When player two's save is written, the hero's mod items are left out of it and
  kept in player two's `refii_blob_refii.hero.mods.bin`. When player two joins and the hero is
  made, those items are given back once, the same way as player one's. If player one loads a
  save while player two is in, player two's kept items are not lost: they are given back when
  player two's hero is made again.
- **Online, on the joiner's machine.** The joiner's own hero is handled the same way: its mod
  items are kept out of the joiner's own save and kept beside it, on the joiner's machine.
- **Online, on the host's machine.** The joiner's hero is not the host's to keep. Nothing is taken
  out of it on the host, and the host's save holds nothing of the joiner's hero.

**Not yet proven in a run:** all of the co-op handling above is in the build but has not yet been
checked in a running game. In particular, it is not yet known whether the host sees an item that
was given back to an online joiner's hero on the joiner's machine. Until those runs are done, do
not rely on a co-op partner's mod items coming back.

### On an Xbox 360 or in Xenia

A Refii save folder copied into a Xenia profile's `4D5307F1/00000001/` loads there; a real 360
takes the same files wrapped into a console-signed package (Refii does not sign one). Copy the
game's seven files; Refii's own files beside them stay behind. Because the game's files hold no
mod items, a stock game loads the save without them, as though they had never been picked up,
apart from the cases under [What is not kept yet](#what-is-not-kept-yet). The items stay in
Refii's own files, in the save folder Refii keeps. A mod record that does reach the game's files
that way shows to a stock game as an unknown entry.

### What is not kept yet

These are current limits. Plan your mod around them:

- **A saved reference to your item resolves to nothing in a game without your mod.** The game keeps
  a few references to a single item by its place in the owner's inventory: an item pointer
  (`CInventoryItemPtr`) kept in the saved script state, and the link from an entity made from an
  inventory item back to that item. Refii saves your item's place as the one it has after the load
  gives it back, so under Refii the reference finds your item again. A stock game or Xenia, which
  gives nothing back, finds no item at that place.
- **Your item comes back unworn if the hero had taken it off to swim.** While the hero swims, the
  game takes some worn items off and remembers them to put back on. A save made then keeps your
  item in the inventory, not worn.
- **An entity made from your record is not saved.** The game never writes it, whatever its type: a
  spawned creature, chest or door is gone after a load (spawn it again from your script after
  `save_loaded`). A weapon of yours that a hero carried is the exception: Refii keeps
  the slot it was in and puts it back there after the load (see
  [When a save is loaded](#when-a-save-is-loaded)). A stock game or Xenia, which gives nothing back,
  loads the hero with that slot empty.
- **Your record inside some other game systems is not left out.** An augment, a shop's restock list
  or a bullet type that is your record, put into the game's own data, is written into the game's
  files as it is. Titles, expressions, abilities and gifts of your record are refused instead (see
  [What a mod record is refused](reference-calls.md#what-a-mod-record-is-refused)). Keep your
  records to items the player carries or wears.
- **If the game's base database cannot be read,** nothing is left out (see
  [For a mod author](#for-a-mod-author)).

### For a mod author

- **Add your items as new records in your patch.** Only a record your `.gdb.tu` / `.gdb.csv` ADDS
  is kept out of the game's files and listed in the stamp's `records`. An item made by overriding a
  game record is still the game's item and is saved like one. Kept items come back by the record
  id they were kept under, so keep that id stable (below).
- **If the game's base database cannot be read,** your records cannot be told from the game's own,
  nothing is left out, and your items are written into the game's files. The log says so with a
  `[gdb-patch]` warning naming the file.
- **Namespace your save keys.** Player store keys and `RefiiModSave` keys must start with your
  mod's folder name and a dot (`souls_combat.level`): that prefix is what is held and put back.
- **Keep ability levels in the player store** (`levelKey` in `ui/abilities.json`), never in the
  game's `HeroAbility` stats: the game's loader has no bound on that index.
- **Keep record ids stable across versions.** A new version is not a missing mod: a save stamped
  with 0.1.0 loads under 0.2.0 as it is and is re-stamped on the next save.
- **A new placement made in the level editor never reaches the game.** The editor gives every new
  placement, a duplicated node too, a record of its own: your level `.gdb.tu` adds it, and
  `<level>.save.tu` places it. The game's save would write that record, and a game without your mod
  has none, so the mount refuses every such placement, in the game and in the editor alike, with a
  warning that names the mod, the file and the records. A level mod keeps its moves and removals of
  the game's own entities and its layer and load-state changes. A whole `<level>.save` you ship is
  not filtered; ship a `.save.tu`.

### Snapshots: a quicksave and a quickload

A Godot script can keep its own copies of the hero's save and load one back without a trip to the
title (RefiiHost, see [the calls](reference-calls.md#members-and-signals)). The Quicksave mod is
built on them.

- **Taking one.** Have the game save first, the way it saves itself: `Refii.save_game(p)` (Godot
  `save_game(player)`) — the body of game Lua's `AutoSaveGame(true, true)`, where `Refii.can_save(p)`
  (`Player.IsAbleToSaveGame` for that player's hero) allows it. When `save_written` arrives with
  `player` 1 and `ok`, `save_snapshot("<mod>.<name>")` copies every file of the
  save folder to `user_data_root/<xuid>/refii-snapshots/<save>/<mod>.<name>/`, beside the title's
  own `4D5307F1/`, so the Load Game list never shows it. A key holds one copy; taking it again
  replaces it once the new copy is whole.
- **Loading one.** `load_snapshot(key)` loads it through the game's own fail-quest reload
  (`LoadFailQuestSave`, the region-lock box's "reload"): the same load-from-save a Continue runs,
  with the loading screen, in the running game. The snapshot's files go into the save folder for
  the load, its main save also as `failquestsave.bin`. Once `level_loaded` arrives the folder gets
  its own files back: the player's main save and the quest's fail-quest save are as they were, and
  a file the game wrote meanwhile is kept. A load the game never finishes is put back after three
  minutes, and a hold a crash left behind is put back before that save next starts.
- **Per save.** A snapshot belongs to the save it was taken from. `snapshot_time` and
  `load_snapshot` answer for the save the session started or last wrote, so another hero never
  loads it.
- **Alone only.** `load_snapshot` refuses in co-op: the partner's game would not follow the load.
