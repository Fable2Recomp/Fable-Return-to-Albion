"""Symbolization: raw guest addresses become IDA's names, offline.

The tables are one-time exports from ONE IDA database — one title, one build — kept at
tools/cache/<Title>/<build>/guest_symbols.tsv and guest_globals.tsv (start\tend\tname and
addr\tname, bare uppercase hex). The older tools/cache/guest_symbols.tsv pair is Fable 2 TU1's
export and stands for Fable2/tu only. A table is used only while the handshake names its title
and build (tu/disc): another executable's names on these addresses would be confidently wrong.
A stale name is still the right function, because code addresses do not move in a fixed XEX image.

Every consumer goes through annotate()/resolve() so an address prints the same way
everywhere: "82170CCC sub_82170050+0x7C".
"""
import bisect
import os
import time

from .channel import handshake_info

CACHE = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "cache")
LEGACY = ("Fable2", "tu")

_key = None      # (title, build) the tables below were loaded for
_checked = 0.0   # when the handshake was last read
_starts = None   # sorted function starts
_ends = []       # end for _starts[i]
_names = []      # name for _starts[i]
_by_name = {}
_globals = {}    # addr -> name
_global_addrs = []


def paths(title, build):
    """The (symbols, globals) tables for one title and build; env overrides win."""
    folder = os.path.join(CACHE, title or "", build or "")
    symbols = os.path.join(folder, "guest_symbols.tsv")
    globals_ = os.path.join(folder, "guest_globals.tsv")
    if (title, build) == LEGACY and not os.path.exists(symbols):
        symbols = os.path.join(CACHE, "guest_symbols.tsv")
        globals_ = os.path.join(CACHE, "guest_globals.tsv")
    return (os.environ.get("REFII_MCP_SYMBOLS", symbols),
            os.environ.get("REFII_MCP_GLOBALS", globals_))


def running():
    """(title, build) the handshake names, alive or not; (None, None) without one."""
    info, _error = handshake_info()
    if not info:
        return None, None
    return info.get("title"), info.get("build")


def where():
    """What the tables are for and where they would be — for a tool's 'no symbols' answer."""
    title, build = running()
    if not title or not build:
        return "no game handshake names the title and build, so no symbol table applies"
    return f"no symbol tables for {title} {build} at {paths(title, build)[0]} — " \
           "export that IDA database's names there"


def _reset():
    global _starts
    _starts = []
    _ends.clear()
    _names.clear()
    _by_name.clear()
    _globals.clear()
    _global_addrs.clear()


def _load():
    global _starts, _key, _checked
    now = time.monotonic()
    if _starts is not None and now - _checked < 1.0:
        return
    _checked = now
    key = running()
    if _starts is not None and key == _key:
        return
    _key = key
    _reset()
    if not key[0] or not key[1]:
        return
    symbols, globals_ = paths(*key)
    try:
        with open(symbols) as table:
            rows = []
            for line in table:
                parts = line.rstrip("\n").split("\t")
                if len(parts) == 3:
                    try:
                        rows.append((int(parts[0], 16), int(parts[1], 16), parts[2]))
                    except ValueError:
                        continue
            rows.sort()
            for start, end, name in rows:
                _starts.append(start)
                _ends.append(end)
                _names.append(name)
                _by_name[name] = start
    except OSError:
        pass
    try:
        with open(globals_) as table:
            for line in table:
                parts = line.rstrip("\n").split("\t")
                if len(parts) == 2:
                    try:
                        _globals[int(parts[0], 16)] = parts[1]
                    except ValueError:
                        continue
        _global_addrs.extend(sorted(_globals))
    except OSError:
        pass


def loaded():
    _load()
    return len(_starts) > 0


def resolve(addr):
    """The symbol at `addr`, or None: exact global, containing function (+offset), or None."""
    _load()
    name = _globals.get(addr)
    if name is not None:
        return name
    index = bisect.bisect_right(_starts, addr) - 1
    if index >= 0 and _starts[index] <= addr < _ends[index]:
        offset = addr - _starts[index]
        return _names[index] if offset == 0 else f"{_names[index]}+0x{offset:X}"
    return None


def lookup(name):
    """A name's address: function start, or a global. None when unknown."""
    _load()
    if name in _by_name:
        return _by_name[name]
    for addr, held in _globals.items():
        if held == name:
            return addr
    return None


def annotate(addresses):
    """hex-string list -> 'ADDR name+off' where known, the bare hex where not."""
    _load()
    out = []
    for text in addresses:
        try:
            symbol = resolve(int(text, 16))
        except (ValueError, TypeError):
            symbol = None
        out.append(f"{text} {symbol}" if symbol else text)
    return out
