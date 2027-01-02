# Put the Chair Down

Villagers no longer carry a chair around after a load.

A villager takes the chair in the left hand while sitting down and while standing up. What a hand holds
is stored with the region, but the behaviour that would put the chair back may not run again after the
load. The original game then never takes the chair out of the hand, and the villager walks the streets
with it.

## How it works

When a region has loaded, the mod looks for villagers who hold a table's chair although they neither sit
nor are about to. It takes the chair out of the hand and puts it back at its own place at the table, with
the same calls the game's seated behaviours use when they are interrupted. Everyone who really sits is
left to the game.

A chair whose place somebody else has taken stays in the hand until the next load.

The mod is Lua only, so switching it on or off needs no rebuild of the game code. It writes nothing of its
own to a save.
