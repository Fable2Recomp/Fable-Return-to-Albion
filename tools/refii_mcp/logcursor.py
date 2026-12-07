"""Reading a log FROM A POINT: the lines written after a cursor, and the cursor after them.

A cursor is `<inode>:<offset>:<mtime_ns>:<path>` — opaque to callers. The inode follows the file
through the guest log's rotation (spdlog renames the full segment and opens a fresh one), so a
cursor taken before a rotation still finds the rest of its segment and then the new one. Only
complete lines are returned: a line still being written stays behind the cursor until it ends.

Pure file reading; no channel, so it also works after the run has exited.
"""
import fnmatch
import os
import re

# The guest's run logs: refii_419.log, its rotated segments, Fable 3's refiii_N.log. Not the hang
# dumps or crash logs in the same folder.
GUEST_LOG = re.compile(r"^refii+_\d+(\.\d+)?\.log(\.\d+)?$")
LAUNCHER_LOG = "refii-launcher.log*"


def family(kind, folder, name=None):
    """The files of one log family in `folder`: [(path, inode, mtime_ns, size)], oldest first.

    kind 'guest' = the guest run logs; 'launcher' = the launcher's; 'file' = exactly `name`
    (godot.log: one file, replaced by a fresh one each run).
    """
    try:
        names = os.listdir(folder)
    except OSError:
        return []
    if kind == "guest":
        names = [n for n in names if GUEST_LOG.match(n)]
    elif kind == "launcher":
        names = [n for n in names if fnmatch.fnmatch(n, LAUNCHER_LOG)]
    else:
        names = [n for n in names if n == name]
    found = []
    for n in names:
        path = os.path.join(folder, n)
        try:
            st = os.stat(path)
        except OSError:
            continue
        found.append((path, st.st_ino, st.st_mtime_ns, st.st_size))
    found.sort(key=lambda entry: entry[2])
    return found


def format_cursor(inode, offset, mtime_ns, path):
    return f"{inode}:{offset}:{mtime_ns}:{path}"


def parse_cursor(text):
    """(inode, offset, mtime_ns, path) or None."""
    parts = str(text or "").split(":", 3)
    if len(parts) != 4:
        return None
    try:
        return int(parts[0]), int(parts[1]), int(parts[2]), parts[3]
    except ValueError:
        return None


def _line_end(path, size):
    """The offset just past the last complete line of the first `size` bytes."""
    if size <= 0:
        return 0
    with open(path, "rb") as handle:
        step = 65536
        end = size
        while end > 0:
            start = max(0, end - step)
            handle.seek(start)
            block = handle.read(end - start)
            at = block.rfind(b"\n")
            if at >= 0:
                return start + at + 1
            end = start
    return 0


def cursor_at_end(path):
    """A cursor after the last complete line of `path` now, or None when it is not there."""
    try:
        st = os.stat(path)
        return format_cursor(st.st_ino, _line_end(path, st.st_size), st.st_mtime_ns, path)
    except OSError:
        return None


def newest(kind, folder, name=None):
    files = family(kind, folder, name)
    return files[-1][0] if files else None


def _read_lines(path, offset):
    """(complete lines from offset, offset after them)."""
    with open(path, "rb") as handle:
        handle.seek(offset)
        data = handle.read()
    end = data.rfind(b"\n")
    if end < 0:
        return [], offset
    text = data[:end + 1].decode("utf-8", errors="replace")
    return text.splitlines(), offset + end + 1


def read_since(cursor, kind, name=None, match="", limit=200):
    """Lines after `cursor` across the family's files; returns a dict with lines + cursor.

    `match` keeps only lines containing it (case-insensitive). At most `limit` lines are
    returned, the LAST ones; `dropped` counts the rest.
    """
    parsed = parse_cursor(cursor)
    if parsed is None:
        return {"ok": False, "error": f"not a log cursor: {cursor!r}"}
    inode, offset, mtime_ns, path = parsed
    folder = os.path.dirname(path)
    files = family(kind, folder, name or os.path.basename(path))

    # Where to start: the cursor's own file (by inode, wherever rotation moved it) from its
    # offset, then every newer file of the family whole. A file whose inode is gone (or that
    # shrank under the cursor) was replaced: everything written after the cursor's time is new.
    plan = []
    own = next((entry for entry in files if entry[1] == inode), None)
    if own is not None and own[3] >= offset:
        plan.append((own[0], offset))
        after = own[2]
        plan.extend((entry[0], 0) for entry in files if entry[2] > after and entry[1] != inode)
    else:
        plan.extend((entry[0], 0) for entry in files if entry[2] > mtime_ns)

    lines = []
    last = (inode, offset, mtime_ns, path)
    for file_path, start in plan:
        try:
            got, end = _read_lines(file_path, start)
            st = os.stat(file_path)
        except OSError:
            continue
        lines.extend(got)
        last = (st.st_ino, end, st.st_mtime_ns, file_path)

    if match:
        needle = match.lower()
        lines = [line for line in lines if needle in line.lower()]
    limit = max(1, int(limit))
    dropped = max(0, len(lines) - limit)
    return {"ok": True, "lines": lines[dropped:], "dropped": dropped,
            "cursor": format_cursor(*last)}
