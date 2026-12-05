"""A tool is one function with its schema, declared where it is implemented.

The single table this replaces held every description at the top of the file and every
implementation in one `if` ladder at the bottom, so adding a tool meant editing two places that
could not see each other — and a tool the game already answered (`elements`, `peek`, `ping`)
sat unexposed because the ladder never grew a branch for it.
"""
from . import channel

TOOLS = []
HANDLERS = {}

# Every tool takes `instance`: which package's game a two-instance run asks. Left out, the call
# reads the one handshake it always read.
INSTANCE_PROPERTY = {
    "type": "string",
    "enum": ["main", "twin", "1", "2"],
    "description": "Which running instance to ask: main (1, the default) or twin (2, the "
                   "'… P2' package of a two-instance run), each found by its own handshake file.",
}


def tool(name, description, properties=None, required=None):
    """Register one MCP tool. The decorated function takes the argument dict, returns a dict.

    A returned dict may carry `_content`: extra MCP content blocks (an image, say) sent
    alongside the JSON. `ok` decides whether the call is reported as an error.
    """
    def register(function):
        TOOLS.append({
            "name": name,
            "description": description,
            "inputSchema": {
                "type": "object",
                "properties": {**(properties or {}), "instance": INSTANCE_PROPERTY},
                **({"required": required} if required else {}),
            },
        })
        HANDLERS[name] = function
        return function

    return register


def call(name, arguments):
    handler = HANDLERS.get(name)
    if handler is None:
        return {"ok": False, "error": f"unknown tool '{name}'"}
    arguments = dict(arguments or {})
    instance = arguments.pop("instance", None)
    path, error = channel.resolve_instance(instance)
    if path is None:
        return {"ok": False, "error": error}
    with channel.selected(path if instance not in (None, "") else None):
        result = handler(arguments)
    if instance not in (None, "") and isinstance(result, dict):
        result.setdefault("instance", {"name": str(instance), "handshake": path})
    return result
