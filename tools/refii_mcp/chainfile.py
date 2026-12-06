"""The chains.toml loader: verified deref recipes by name, per title and build. See the file's
own header rule — nothing enters it unverified."""
import os
import tomllib

from .channel import handshake_info

CHAINS = os.environ.get(
    "REFII_MCP_CHAINS",
    os.path.join(os.path.dirname(os.path.abspath(__file__)), "chains.toml"),
)

_loaded = None


def _file():
    global _loaded
    if _loaded is None:
        try:
            with open(CHAINS, "rb") as file:
                _loaded = tomllib.load(file)
        except (OSError, tomllib.TOMLDecodeError):
            _loaded = {}
    return _loaded


def running():
    """(title, build) of the run the handshake names (alive or not), or (None, None)."""
    info, _error = handshake_info()
    if not info:
        return None, None
    return info.get("title"), info.get("build")


def all_chains(title=None):
    """The chains of `title` (default: the running title): {name: entry}."""
    if title is None:
        title, _ = running()
    chains = _file().get(title or "", {})
    return chains if isinstance(chains, dict) else {}


def get(name, title=None, build=None):
    """(base_addr, deref_list, note, fields) or an error string. fields: [{off, type, name}] with
    type in u8/u16/u32/s32/f32/ptr — the typed-dump layer over a verified chain."""
    if title is None and build is None:
        title, build = running()
    if not title or not build:
        return "no running game names its title and build (handshake `title`/`build`) — " \
               "a chain's base differs per executable"
    entry = all_chains(title).get(name)
    if not isinstance(entry, dict):
        known = ", ".join(sorted(all_chains(title))) or "none"
        return f"no chain named {name!r} on {title} — {title} has: {known}"
    bases = entry.get("base", {})
    if not isinstance(bases, dict) or build not in bases:
        return f"{name!r} is not verified on {title} {build} — only on {', '.join(bases) or 'no build'}"
    try:
        base = int(str(bases[build]), 16)
        deref = [int(o) for o in entry.get("deref", [])]
    except (ValueError, TypeError):
        return f"{name!r} on {title} {build} is malformed in chains.toml"
    fields = [f for f in entry.get("fields", []) if isinstance(f, dict)]
    return base, deref, str(entry.get("note", "")), fields
