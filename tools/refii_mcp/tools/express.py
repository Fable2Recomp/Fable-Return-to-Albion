"""refii_express: a player's expressions, through the Refii expression calls."""
import time

from ..registry import tool
from .play import context, lua_str, run

STATUS = ("return {performing = try(ExpressionPerformer.IsPerformingExpression, h), "
          "sweetSpot = try(ExpressionPerformer.WasSweetSpotHit, h)}")


@tool(
    "refii_express",
    "A player's expressions. do='list' (default): Refii.expressions(p), the performer's known "
    "expressions (record, id, extendable; Fable 2 also uses). do='perform': "
    "Refii.perform_expression(p, record) at whatever the hero faces or targets (`record` as "
    "the list gives it, or the expression's name on Fable 3; held=true leaves an extendable one "
    "unreleased on Fable 2), then reports IsPerformingExpression and, on Fable 2, WasSweetSpotHit. "
    "do='release': Refii.release_expression(p). Dog tricks are expressions too.",
    {
        "do": {"type": "string", "enum": ["list", "perform", "release", "status"]},
        "record": {"type": ["string", "integer"],
                   "description": "perform: the record ('0x…' or a number) or a Fable 3 name."},
        "held": {"type": "boolean", "description": "perform: keep it held (Fable 2)."},
        "player": {"type": "integer", "description": "1 (default) or 2."},
    },
)
def express(args):
    title, player, error = context(args)
    if error:
        return {"ok": False, "error": error}
    verb = str(args.get("do") or "list")
    if verb == "list":
        reply = run(title, player, "return Refii.expressions(P)")
        return {"ok": True, "expressions": reply.get("value")} if reply.get("ok") else reply
    if verb == "status":
        return run(title, player, STATUS)
    if verb == "release":
        return run(title, player, "return Refii.release_expression(P)")
    if verb != "perform":
        return {"ok": False, "error": "do is list, perform, release or status"}
    record = args.get("record")
    if record is None or str(record).strip() == "":
        return {"ok": False, "error": "perform needs record (refii_express do=list)"}
    text = str(record).strip()
    literal = text if text.isdigit() else lua_str(text)
    extra = ", true" if args.get("held") and title == "Fable2" else ""
    if title == "Fable3" and text.lower().startswith("0x"):
        # Fable 3's perform_expression takes the record ID (the list's `id`), not its "0x…" text.
        body = (f"for _, x in ipairs(Refii.expressions(P) or {{}}) do if x.record == {literal} then "
                "return Refii.perform_expression(P, x.id) end end error('not a known expression')")
    else:
        body = f"return Refii.perform_expression(P, {literal}{extra})"
    reply = run(title, player, body)
    if not reply.get("ok"):
        return reply
    time.sleep(0.3)
    status = run(title, player, STATUS)
    return {"ok": reply.get("value") is not False, "performed": reply.get("value"),
            **(status.get("value") or {})}
