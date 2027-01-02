# Seen It All

The "!" beside Clothing in the pause menu goes away once the player has looked at all their clothes.

The hero holds every outfit of the game from the start, and the Outfits page lists one only once the
hero owns a piece of it. The original game counts the unlisted outfits as new too. They cannot be
looked at, so "Clothing !" stays for good. With this mod only the outfits the page lists count. A new
piece of clothing, or an outfit that appears on the page, still shows the "!".

## How it works

This is a hard mod: `native/clothing_badge.cpp` is compiled into the game code, so the launcher asks
for consent and rebuilds the game code once when the mod is switched on or off.

The pause menu counts the hero's items by category and then labels its rows. The mod wraps
`lhCharString_CtorFromCStr`, recognises the one call between the two, and replaces the count of new
outfits with the number of new outfits the hero owns a piece of. That is the test the Outfits page
makes, with the game's own list of an outfit's pieces.

The mod writes nothing to a save, and it marks nothing as seen.
