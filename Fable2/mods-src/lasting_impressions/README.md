# Lasting Impressions

Villagers keep the lasting part of a gift, an expression or a deed while the hero travels.

Each of them changes a villager's opinion for about five minutes, and half of its peak is meant to
stay for good. When the effect runs out while the hero is in another region, the original game drops
that half. A spouse's love then falls with every long trip, no matter how many gifts came before it.
With this mod the half stays. Bad deeds keep theirs too. The normal daily loss of love is unchanged,
and love that was already lost does not come back.

## How it works

This is a hard mod: `native/opinion_event_load.cpp` is compiled into the game code, so the launcher
asks for consent and rebuilds the game code once when the mod is switched on or off.

When a region loads, the game reads its villagers' opinion events back and drops those whose time is
over. The mod wraps `Serializer_SerializeInt32`, recognises the one call that reads an event's start
frame, and makes the check after it keep the event. The game's own expiry then adds the lasting half
within the game's own limits and removes the event, so nothing counts twice.

One difference from staying in the region remains: the small bonus for the hero's renown is not worked
out yet right after a load, so the lasting half is added without it.

The mod writes nothing of its own to a save. In co-op both players need it.
