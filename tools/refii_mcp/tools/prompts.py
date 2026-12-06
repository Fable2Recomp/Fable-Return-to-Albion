"""refii_prompts: the interaction prompts the guest states ("A: Open", "Talk"), with their entity."""
import re

from ..channel import ask
from ..registry import tool

# A prompt is a POOLED (HUD-element) icon. F2 CECOnActionUse_Update requests type 0x22 unless the
# target's WorldIconType overrides it (TU1 0x82822754 / disc 0x827541D4 `mr r29,r10`), 0x23 to
# hold; F3 pools its button prompts and the hold icon 35. The pool's other occupants are the
# player markers 52 / 53.
MARKERS = (52, 53)
HOLD = 35


def is_prompt(icon):
    return bool(icon.get("pooled")) and icon.get("type") not in MARKERS


def pooled_titles(slots):
    """{slot: text} for pooled icons, from the HUD elements WorldIcon{slot+1} that draw them."""
    reply = ask({"op": "hud", "match": "WorldIcon"}, timeout=15.0)
    found = {}
    for piece in reply.get("pieces") or []:
        parts = re.split(r"[./]", str(piece.get("id") or ""))
        for slot in slots:
            if f"WorldIcon{slot + 1}" in parts:
                texts = [text for text in piece.get("texts") or [] if text]
                if texts:
                    found.setdefault(slot, []).extend(texts)
    return {slot: " ".join(texts) for slot, texts in found.items()}


@tool(
    "refii_prompts",
    "The interaction prompts up now, as the guest states them (the world-icon table its prompt "
    "manager fills: HostBridge.GetWorldSprites through the `worldicons` op): every POOLED icon "
    "but the player markers, with kind (use / hold), the entity it is for (guest address, "
    "hex), the anchor (guest axes), alpha, the player it is shown to. A pooled Fable 2 prompt "
    "draws its text on the HUD element WorldIcon{slot+1}: the empty title is filled from there "
    "(drawnTitle). Fable 3's labelled choices ('Interact', 'Hold Hands') are its stated choice "
    "records whose icon is drawn, under `choices` (the `prompts` title op). all=true returns "
    "every stated world icon (signs, income, opinion, quest markers) instead of prompts only.",
    {
        "all": {"type": "boolean", "description": "Every world icon, not only prompts (default false)."},
        "player": {"type": "integer", "description": "Only those shown to player 1 or 2."},
    },
)
def prompts(args):
    reply = ask({"op": "worldicons"}, timeout=15.0)
    if not reply.get("ok"):
        return reply
    icons = reply.get("icons") or []
    if not args.get("all"):
        icons = [icon for icon in icons if is_prompt(icon)]
    if args.get("player") is not None:
        icons = [icon for icon in icons if icon.get("player") == int(args["player"])]
    for icon in icons:
        if is_prompt(icon):
            icon["kind"] = "hold" if icon.get("type") == HOLD else "use"
    slots = [icon["slot"] for icon in icons
             if icon.get("pooled") and not icon.get("title") and icon.get("slot", -1) >= 0]
    if slots:
        drawn = pooled_titles(slots)
        for icon in icons:
            if icon.get("slot") in drawn and not icon.get("title"):
                icon["drawnTitle"] = drawn[icon["slot"]]
    out = {"ok": True, "count": len(icons), "prompts" if not args.get("all") else "icons": icons}
    # A title without the op (Fable 2) answers it as unknown: no `choices` key then.
    choices = ask({"op": "prompts"}, timeout=15.0)
    if choices.get("ok") and isinstance(choices.get("choices"), list):
        out["choices"] = choices["choices"]
        out["count"] += len(choices["choices"])
    return out
