"""refii_prompts: the interaction prompts the guest states ("A: Open", "Talk"), with their entity."""
import re

from ..channel import ask
from ..registry import tool

# The prompt types the guest raises for a use: F2 CECOnActionUse_Update `li r29,0x22` (use) and
# `li r29,0x23` (hold); F3 raises its one "Interact" icon as 0x22 (research/playctl/world/SHEET.md).
KINDS = {34: "use", 35: "hold"}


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
    "manager fills: HostBridge.GetWorldSprites through the `worldicons` op): kind (use / hold), "
    "title (\"Open\", \"Talk\", the knock / examine tags), the entity it is for (guest address, "
    "hex), the anchor (guest axes), alpha, the player it is shown to. A pooled Fable 2 prompt "
    "draws its text on the HUD element WorldIcon{slot+1}: an empty title is filled from there "
    "(drawnTitle). all=true returns every stated world icon (signs, income, opinion, quest "
    "markers) instead of prompts only.",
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
        icons = [icon for icon in icons if icon.get("type") in KINDS]
    if args.get("player") is not None:
        icons = [icon for icon in icons if icon.get("player") == int(args["player"])]
    for icon in icons:
        if icon.get("type") in KINDS:
            icon["kind"] = KINDS[icon["type"]]
    slots = [icon["slot"] for icon in icons
             if icon.get("pooled") and not icon.get("title") and icon.get("slot", -1) >= 0]
    if slots:
        drawn = pooled_titles(slots)
        for icon in icons:
            if icon.get("slot") in drawn and not icon.get("title"):
                icon["drawnTitle"] = drawn[icon["slot"]]
    return {"ok": True, "count": len(icons), "prompts" if not args.get("all") else "icons": icons}
