"""What the guest states about its UI: the screen, the rows, the front end, the live elements."""
from ..channel import ask
from ..registry import tool
from .gamelua import running_title


def f3ui(match, limit=40):
    """Fable 3's per-document element readout (its title op `f3ui`: Fable3HudDocument.Describe)."""
    reply = ask({"op": "f3ui", "match": match, "limit": limit}, timeout=15.0)
    reply["source"] = "f3ui (Fable 3: per presentation document)"
    return reply


@tool(
    "refii_state",
    "What the RUNNING game states about its UI right now: which in-game screen is up "
    "(None/31 means no menu), the pause gate's screen id, modal mode, current tab, which "
    "screen the menu spawn capture belongs to, and the world-map region sample. Fable 3 has no "
    "Fable 2 screen manager: its screen is the GUI screen the guest states while its GUI pause mode "
    "is on top ('None' / 31 otherwise), and its pause state the same statement.",
)
def state(_args):
    return ask({"op": "state"})


@tool(
    "refii_rows",
    "The menu spawn capture as the guest last stated it — every row's name, parent, resolved "
    "label, id, event type and rating, plus the generation and the screen the population "
    "belongs to. Fable 3: the rows of every Godot list screen up now (screen, index, name, label, "
    "ghosted, selected) — the names refii_menu event presses.",
)
def rows(_args):
    return ask({"op": "rows"})


@tool(
    "refii_frontend",
    "The FRONT END's state — title vs main menu, its state word (title: 9 legal, 0 idle, 8 the "
    "attract movie, 10/11 starting, 12 a warning), whether A is armed, the "
    "cursor row, and the scene slide (slide 1 on the main menu is PressStart, before the row "
    "list is up). `refii_state` cannot see this: the front end is a different GUI object from "
    "the in-game screen manager, so a run parked on the title or the gender card shows only "
    "'no manager' there. Fable 3: its 'Press START' splash (state 1 fade in, 2 pulsing, 3 held; "
    "canPressA = up and pulsing; press START, not A).",
)
def frontend(_args):
    return ask({"op": "frontend"})


@tool(
    "refii_elements",
    "The RESOLVED state of every live element whose name contains `match`, across every book "
    "that is up: active, drawn, opacity and node position. This is where a page bug actually "
    "lives — a channel write that is bound but ineffective looks identical in the logs and "
    "different here. Case-sensitive substring match on the element name.",
    {
        "match": {"type": "string", "description": "Substring of the element name. Required."},
        "limit": {"type": "integer", "description": "Max lines per book (default 40)."},
    },
    ["match"],
)
def elements(args):
    match = str(args.get("match", ""))
    if not match:
        return {"ok": False, "error": "elements needs a match — it will not dump every book"}
    if running_title() == "Fable3":
        return f3ui(match, args.get("limit", 40))
    return ask({"op": "elements", "match": match, "limit": args.get("limit", 40)}, timeout=15.0)


@tool(
    "refii_hud",
    "The in-game HUD as the HUD view built it (the channel's `hud` op): every built piece whose "
    "id contains `match` (case-insensitive) — id, visible, position, scale, text bounds, the "
    "texts it shows and its bound tracks — plus the guest's stated health meters (0..100), the "
    "spell-assign state and the guest's own meter. LIMITS (until the per-player readout lands): "
    "ONE view only (the current HUD view, not each player's half); positions are the HUD "
    "canvas's 3D global coordinates (centre origin, +Y up), NOT window pixels; mod pieces, world "
    "icons (badges), wheels and boxes are not in it. Side effect: reading resets the HUD walk's "
    "timing counters (bindProfile / walkProfile), so the first reply's times are zero. On Fable 3 "
    "this is the `f3ui` readout instead: per presentation document (hud.bgf, interactionmode.bgf, the "
    "box frames), each element's stated and resolved state.",
    {
        "match": {"type": "string",
                  "description": "Substring of the piece id (default: every piece)."},
    },
)
def hud(args):
    if running_title() == "Fable3":
        return f3ui(str(args.get("match", "")), 60)
    return ask({"op": "hud", "match": str(args.get("match", ""))}, timeout=15.0)
