"""Looking at the game."""
import base64
import io
import os
import time

from ..channel import SHOTS, ask
from ..registry import tool

# The inline copy is a reading aid, not the artefact: wide enough that a menu row's text and a
# page's layout are legible, small enough that a screenshot does not cost megabytes of context
# every time one is taken. The full-resolution PNG is always written and always named.
INLINE_WIDTH = 1280
INLINE_QUALITY = 82


def _inline(path, quality=None):
    """The shot as an MCP image block, downscaled. Returns (blocks, note)."""
    try:
        from PIL import Image
    except ImportError:
        return [], "Pillow is not installed — read the returned path to view the shot"

    try:
        with Image.open(path) as image:
            image = image.convert("RGB")
            if image.width > INLINE_WIDTH:
                height = round(image.height * INLINE_WIDTH / image.width)
                image = image.resize((INLINE_WIDTH, height), Image.LANCZOS)
            buffer = io.BytesIO()
            image.save(buffer, "JPEG", quality=max(10, min(int(quality), 95)) if quality else INLINE_QUALITY)
    except OSError as error:
        return [], f"the shot could not be re-encoded for viewing ({error}) — read the path"

    return [{
        "type": "image",
        "data": base64.b64encode(buffer.getvalue()).decode(),
        "mimeType": "image/jpeg",
    }], None


def crop_box(width, height, region=None, player=None, split=False, stacked=False):
    """(left, top, right, bottom) of the window to keep, or (None, error).

    `region` is [x, y, w, h] in window pixels, clamped to the window. `player` 1 or 2 is that
    player's half of a local split (side by side: player one left; stacked: player one on top,
    the order GameSplitView lays its two views out in); with no split it is the whole window.
    """
    if region is not None and player is not None:
        return None, "give region or player, not both"
    if region is not None:
        try:
            x, y, w, h = (int(round(float(v))) for v in region)
        except (TypeError, ValueError):
            return None, "region is [x, y, w, h] in window pixels"
        left, top = max(0, x), max(0, y)
        right, bottom = min(width, x + w), min(height, y + h)
        if right <= left or bottom <= top:
            return None, f"region {list(region)} is outside the {width}x{height} window"
        return (left, top, right, bottom), None
    if player is not None:
        if int(player) not in (1, 2):
            return None, "player is 1 or 2"
        if not split:
            return (0, 0, width, height), None
        first = int(player) == 1
        if stacked:
            middle = height // 2
            return ((0, 0, width, middle) if first else (0, middle, width, height)), None
        middle = width // 2
        return ((0, 0, middle, height) if first else (middle, 0, width, height)), None
    return (0, 0, width, height), None


def _split_layout():
    """(drawn split, stacked) as the game states it now (refii_camera's coopScreen)."""
    reply = ask({"op": "camera"}, timeout=15.0)
    screen = reply.get("coopScreen") or {}
    return bool(screen.get("drawnSplit")), bool(screen.get("stacked"))


def _derived(path, args):
    """Write the cropped / scaled JPEG beside the full shot. Returns (info, error)."""
    try:
        from PIL import Image
    except ImportError:
        return None, "Pillow is not installed — region/player/scale/quality need it"
    player = args.get("player")
    split, stacked = _split_layout() if player is not None else (False, False)
    with Image.open(path) as image:
        image = image.convert("RGB")
        box, error = crop_box(image.width, image.height, args.get("region"), player,
                              split, stacked)
        if box is None:
            return None, error
        image = image.crop(box)
        scale = max(0.05, min(float(args.get("scale", 1.0)), 1.0))
        if scale < 1.0:
            image = image.resize((max(1, round(image.width * scale)),
                                  max(1, round(image.height * scale))), Image.LANCZOS)
        quality = max(10, min(int(args.get("quality", INLINE_QUALITY)), 95))
        out = os.path.splitext(path)[0] + "-crop.jpg"
        image.save(out, "JPEG", quality=quality)
    info = {"crop": out, "box": list(box), "size": [image.width, image.height]}
    if player is not None:
        info["split"] = {"drawn": split, "stacked": stacked}
    return info, None


@tool(
    "refii_shot",
    "Write a PNG of the game window and RETURN IT, so the screen can be looked at in the same "
    "call. The full-resolution file is kept and its path returned as well — read that when a "
    "detail is too small to judge in the inline copy. Cheaper looks: `region` [x, y, w, h] "
    "(window pixels) or `player` (1 or 2: that player's half of a local split, from the game's "
    "own split state; the whole window when not split), `scale` (0.05..1) and `quality` (JPEG "
    "10..95) make a cropped JPEG beside the PNG (`crop`), and the inline copy is that crop.",
    {
        "name": {"type": "string", "description": "Optional label for the file name."},
        "inline": {
            "type": "boolean",
            "description": "Return the image itself as well as the path (default true).",
        },
        "region": {"type": "array", "items": {"type": "number"},
                   "description": "[x, y, w, h] in window pixels to keep."},
        "player": {"type": "integer", "description": "1 or 2: that player's split half."},
        "scale": {"type": "number", "description": "Scale the crop by this (0.05..1)."},
        "quality": {"type": "integer", "description": "JPEG quality of the crop (default 82)."},
        "keep_full": {"type": "boolean",
                      "description": "With a crop: keep the full PNG too (default true)."},
    },
)
def shot(args):
    os.makedirs(SHOTS, exist_ok=True)
    label = "".join(c if c.isalnum() else "-" for c in str(args.get("name", "shot"))) or "shot"
    path = os.path.join(SHOTS, f"{time.strftime('%H%M%S')}-{label}.png")

    reply = ask({"op": "shot", "path": path}, timeout=15.0)
    if not reply.get("ok") or not reply.get("saved"):
        return reply

    shown = path
    if any(args.get(key) is not None for key in ("region", "player", "scale", "quality")):
        try:
            info, error = _derived(path, args)
        except OSError as failure:
            info, error = None, f"the shot could not be cropped ({failure})"
        if info is None:
            reply["ok"] = False
            reply["error"] = error
            return reply
        reply.update(info)
        shown = info["crop"]
        if args.get("keep_full", True) is False:
            os.remove(path)
            reply["path"] = None

    if args.get("inline", True):
        blocks, note = _inline(shown, args.get("quality"))
        if blocks:
            reply["_content"] = blocks
        if note:
            reply["note"] = note

    return reply
