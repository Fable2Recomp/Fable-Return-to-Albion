"""The host's own cost, Tracy captures, and the per-frame CSV — the render-phase discipline
(every number names its phase) with the collection automated."""
import csv
import glob
import os
import shutil
import subprocess
import time

from ..channel import SHOTS, ask
from ..registry import tool


@tool(
    "refii_metrics",
    "Godot's own frame cost — FPS, process/physics ms, draw calls, primitives, video "
    "memory, node count. The half the guest counters cannot see; refii_perf is the other "
    "half.",
)
def metrics(_args):
    return ask({"op": "metrics"})


@tool(
    "refii_cloth",
    "Every live cloth body — the entity node it hangs under, the model, vertices, the "
    "distance fade weight, relaxation iterations and residual, whether it sleeps, and its "
    "solve and upload cost — with the totals per frame. The main-thread share of the cloth "
    "is the upload figure; the solve runs on worker threads.",
)
def cloth(_args):
    return ask({"op": "cloth"}, timeout=15.0)


def _motion_summary(rows):
    """Frame-to-frame motion of a drawn-position trace: what a viewer sees as judder.

    A backward step is one whose direction opposes the step before it — the drawn point went
    back on itself. Speeds are metres per second between consecutive frames; their spread is the
    unevenness of motion the guest stated as smooth.
    """
    steps = []
    for before, after in zip(rows, rows[1:]):
        dt = (after["usec"] - before["usec"]) / 1e6
        if dt <= 0:
            continue
        delta = [a - b for a, b in zip(after["pos"], before["pos"])]
        steps.append((delta, dt))
    moving = [(d, dt) for d, dt in steps if sum(c * c for c in d) > 1e-10]
    if len(moving) < 3:
        return {"frames": len(rows), "moving": len(moving),
                "note": "the camera barely moved — pan or walk while the trace runs"}
    backward = 0
    for (d0, _), (d1, _) in zip(moving, moving[1:]):
        if sum(a * b for a, b in zip(d0, d1)) < 0:
            backward += 1
    speeds = [sum(c * c for c in d) ** 0.5 / dt for d, dt in moving]
    mean = sum(speeds) / len(speeds)
    spread = (sum((v - mean) ** 2 for v in speeds) / len(speeds)) ** 0.5
    return {
        "frames": len(rows),
        "moving": len(moving),
        "backwardSteps": backward,
        "meanSpeed": round(mean, 4),
        "speedSpreadPercent": round(100.0 * spread / mean, 1) if mean > 0 else None,
        "slowestOverMean": round(min(speeds) / mean, 3) if mean > 0 else None,
        "fastestOverMean": round(max(speeds) / mean, 3) if mean > 0 else None,
    }


@tool(
    "refii_camera",
    "The drawn camera's smoothness, measured. Call with `trace` = a frame count to ARM a "
    "per-frame recording of the drawn camera position, move the camera in the game while it "
    "runs, then call again with no arguments to read it back summarised: backward steps (the "
    "drawn point reversing on itself — visible judder), the spread of frame-to-frame speed, "
    "and the playhead's swap health (`lastSwapAlpha` 1.0 = the pair landed on time, "
    "`worstSwapError` = furthest from it, `restarts` = discontinuities). `raw` returns the "
    "rows as well. Reads only; arming a trace changes nothing on screen.",
    {
        "trace": {"type": "integer", "description": "Arm a recording of this many frames."},
        "raw": {"type": "boolean", "description": "Include the per-frame rows (default false)."},
    },
)
def camera(args):
    if args.get("trace") is not None:
        return ask({"op": "camera", "trace": max(1, min(int(args["trace"]), 20000))})
    reply = ask({"op": "camera"})
    if not reply.get("ok", False):
        return reply
    rows = reply.get("trace") or []
    reply["motion"] = _motion_summary(rows)
    if not args.get("raw"):
        reply.pop("trace", None)
    return reply


_RENDER_LEVERS = {
    "sunShadow": {"type": ["boolean", "null"],
                  "description": "Force the sun's shadow on/off; null hands it back to the level."},
    "sunSplits": {"type": ["integer", "null"],
                  "description": "Force the sun's cascade count; null hands it back."},
    "entities": {"type": "boolean", "description": "Show or hide every guest-driven entity."},
    "reflections": {"type": "boolean", "description": "Water reflection viewports on/off."},
    "reflectionCadence": {"type": "integer", "description": "Frames between reflection updates."},
    "hud": {"type": "boolean", "description": "The HUD view on/off."},
    "fx": {"type": "boolean", "description": "The displacement FX layer on/off."},
    "vsync": {"type": "string", "enum": ["off", "on", "adaptive", "mailbox"],
              "description": "Present mode. Under any vsync mode fps measures the display."},
    "maxFps": {"type": "integer", "description": "Frame cap; 0 is uncapped."},
    "shadowBudget": {"type": "integer", "description": "Placed lights allowed to cast shadows."},
    "lightDebug": {"type": "integer",
                   "description": "Shader view of ONE lighting term: 1 bake, 2 direct, 3 raw albedo, "
                                  "4 normal-map darken, 5 bake mode, 8 view normal, 9 light on white, "
                                  "10 facing (green front / red back); "
                                  "0 off. SET IT BACK TO 0."},
    "gi": {"type": "boolean", "description": "Godot's dynamic GI (SDFGI) on/off, to read its cost as a difference."},
    "fillFloor": {"type": "number",
                  "description": "Share of the mean authored bake kept as a flat unoccluded floor (default 0.2); the "
                                 "rest is the ambient the GI traces. 0 is the floor off."},
    "giHalf": {"type": "boolean",
               "description": "Resolve the GI at half the frame's resolution (the default) or at every pixel."},
    "staticHiZ": {"type": "boolean", "description": "Unified GPU Hi-Z static prop/terrain culling on/off."},
    "deepAudit": {"type": "boolean", "description": "Gated 2 Hz behind-wall leak detector on/off."},
    "propShadow": {"type": "boolean",
                   "description": "Prop batches cast through a merged cast-only twin; false hands each batch its own "
                                  "shadow back at once. Single-node props are not switched by it."},
    "reflectContract": {"type": "boolean",
        "description": "The mirrors follow the guest's reflection contract (terrain, props, sky; no entities, no sun cascades); false reflects everything but the water, cascades included."},
    "shadowProxy": {"type": "boolean",
                    "description": "Characters cast through one merged cast-only mesh; false hands each body its "
                                   "own shadow back within a reconcile pass (watch shadowProxies fall to 0)."},
    "exposureLock": {"type": ["number", "null"],
                     "description": "Pin the exposure gain for like-for-like shots; null hands it back."},
    "placedShadowBlur": {"type": "number",
                         "description": "Every placed light's ShadowBlur; Godot's default is 1."},
    "placedShadowBias": {"type": ["number", "null"],
                         "description": "Every placed light's ShadowBias; null is the per-type "
                                        "default (omni 0.1, spot 0.03)."},
    "placedShadowNormalBias": {"type": "number",
                               "description": "Every placed light's ShadowNormalBias; default 1."},
    "positionalFilter": {"type": "integer",
                         "description": "Omni/spot soft shadow filter, 0 hard .. 5 ultra; "
                                        "project default 2."},
    "positionalAtlas": {"type": "integer",
                        "description": "Omni/spot shadow atlas edge in texels; default 4096."},
    "lightBudget": {"type": "integer", "description": "Placed lights kept lit; 0 is all."},
    "shaderCeiling": {"type": ["object", "string"],
                      "description": "Per category (props, trees, terrain, entities; `all` fills the rest): off, "
                                     "flat (constant unshaded colour, the vertex kept only where it moves), flatcut "
                                     "(flat, alpha tests kept) or hide. `\"all\":\"unshaded\"` is Godot's own unshaded "
                                     "debug draw (materials still run, lights and shadows go). Each request states "
                                     "the whole ceiling; \"off\" restores the original materials."},
    "lightRangeScale": {"type": "number", "description": "Every placed light's reach, scaled."},
    "poseFullRate": {"type": "number",
                     "description": "Radius in metres inside which rigs pose every step."},
    "feedEveryFrame": {"type": "boolean", "description": "Walk the entity feed every frame."},
}


@tool(
    "refii_render",
    "The live render levers, for bisecting a frame's cost: with no arguments it only REPORTS "
    "their state (plus the hero's position and the lighting weights). WITH arguments it "
    "CHANGES THE RUNNING GAME, visibly and until set back or the game restarts — switch one "
    "thing, read refii_metrics, switch it back. Turn vsync off first or fps measures the "
    "display, not the machine.",
    _RENDER_LEVERS,
)
def render(args):
    request = {"op": "render"}
    for name in _RENDER_LEVERS:
        if name in args:
            request[name] = args[name]
    return ask(request)


@tool(
    "refii_fx",
    "The drawn LIVE particle effects nearest the eye, one line each: guest handle, the bank "
    "effect it resolved to (and its harvested name when known), distance, placement, the "
    "intensity the guest states for the instance, and what our simulation holds for it. "
    "Answers 'the trail is three blobs' with the effect's numbers instead of a screenshot.",
    {
        "count": {"type": "integer", "description": "How many effects (default 16, max 128)."},
    },
)
def fx(args):
    request = {"op": "fx"}
    if args.get("count") is not None:
        request["count"] = int(args["count"])
    return ask(request)


@tool(
    "refii_fxlayer",
    "The additive particle layer, measured live: whether it is up and resolvable, whether "
    "anything drew on it this frame, its pixel statistics (mean of the per-pixel max channel, "
    "peak, lit-pixel count), and its gain — which `gain` changes on the spot, so a faint "
    "trail can be dialled by eye without a rebuild. `dump` saves the layer as a PNG under "
    "~/.cache/refii-scratch/fxlayer.",
    {
        "gain": {"type": "number", "description": "New gain for the layer (0..64)."},
        "dump": {"type": "boolean", "description": "Also write the layer image to scratch."},
    },
)
def fxlayer(args):
    request = {"op": "fxlayer"}
    if args.get("gain") is not None:
        request["gain"] = float(args["gain"])
    if args.get("dump"):
        request["dump"] = True
    return ask(request)


@tool(
    "refii_mark",
    "Drop a marker: a [mark] line into the game's log and a message onto the Tracy "
    "timeline, so 'pressed A here' lines up with the surrounding traffic when either is "
    "read later.",
    {
        "text": {"type": "string", "description": "The marker text."},
    },
    ["text"],
)
def mark(args):
    return ask({"op": "mark", "text": str(args.get("text", ""))})


@tool(
    "refii_trace",
    "Capture N seconds of the game's own in-process Tracy (no socket: the capture runs inside "
    "the game, as the F4 Tracy tab's does) and return where the time went: the top zones by "
    "self time, the slowest frames, and lock contention. Starts a capture unless one is live, "
    "then stops it; with keep=true the capture is also saved as a .tracy file in the game's "
    "captures folder (openable in Tracy's desktop viewer). Needs tracy = true in refii.toml.",
    {
        "seconds": {"type": "integer", "description": "Capture length (default 10, max 120)."},
        "top": {"type": "integer", "description": "Zones to report (default 20)."},
        "guestStacks": {"type": "boolean", "description": "Sample the guest threads' call stacks too (default true)."},
        "keep": {"type": "boolean", "description": "Save the capture as a .tracy file (default false)."},
    },
)
def trace(args):
    seconds = max(1, min(int(args.get("seconds", 10)), 120))
    status = ask({"op": "tracy", "action": "status"})
    if not status.get("ok"):
        return status
    started = False
    if status.get("state") not in ("live", "connecting"):
        reply = ask({"op": "tracy", "action": "start", "guestStacks": bool(args.get("guestStacks", True))})
        if not reply.get("ok"):
            return reply
        started = True
    time.sleep(seconds)
    if started:
        ask({"op": "tracy", "action": "stop"})

    top = max(1, min(int(args.get("top", 20)), 100))
    result = {
        "ok": True,
        "seconds": seconds,
        "status": ask({"op": "tracy", "action": "status"}),
        "zones": ask({"op": "tracy", "action": "zones", "top": top, "sort": "self"}).get("zones"),
        "slowestFrames": sorted(
            ask({"op": "tracy", "action": "frames", "last": 2000}).get("frames") or [],
            key=lambda f: f.get("ms", 0), reverse=True)[:10],
        "locks": (ask({"op": "tracy", "action": "locks"}).get("locks") or [])[:10],
    }
    if args.get("keep") and started:
        saving = ask({"op": "tracy", "action": "save"})
        result["trace"] = saving.get("saving") or saving.get("error")
        for _ in range(240):
            time.sleep(0.5)
            state = ask({"op": "tracy", "action": "status"})
            if "saving" not in state:
                result["saved"] = state.get("lastSave")
                break
    return result


@tool(
    "refii_tracy",
    "The game's in-process Tracy capture over the debug channel — the same data as the F4 "
    "Tracy tabs. action: status | start [limitMB, guestStacks] | stop | discard | save [path] | "
    "frames [last | first, count] | threads | zones [top, sort self|total|p95|max|count|mean] | "
    "find [zone, slowest] | samples [mode functions|top-down|bottom-up, top, depth, minPercent] | "
    "locks | memory [pool, top] | plots [plot, points] | messages [last]. Ranges: lastSeconds, "
    "or frame (an index from frames); thread narrows zones/find/samples to one thread (name or "
    "part of one). Times are ms from the capture's start.",
    {
        "action": {"type": "string", "description": "What to do or read (default status)."},
        "zone": {"type": "string"}, "thread": {"type": "string"}, "mode": {"type": "string"},
        "sort": {"type": "string"}, "pool": {"type": "string"}, "plot": {"type": "string"},
        "path": {"type": "string"},
        "top": {"type": "integer"}, "last": {"type": "integer"}, "first": {"type": "integer"},
        "count": {"type": "integer"}, "slowest": {"type": "integer"}, "depth": {"type": "integer"},
        "points": {"type": "integer"}, "frame": {"type": "integer"}, "limitMB": {"type": "integer"},
        "lastSeconds": {"type": "number"}, "minPercent": {"type": "number"},
        "guestStacks": {"type": "boolean"},
    },
)
def tracy(args):
    request = {"op": "tracy"}
    request.update({k: v for k, v in args.items() if v is not None})
    request.setdefault("action", "status")
    return ask(request, timeout=30.0)


@tool(
    "refii_gpu",
    "Godot's own per-pass GPU timings from the running game — shadows, opaque, sky, "
    "transparent, SDFGI, fog, tonemap — as rolling averages, peaks and the last frame: the "
    "split of refii_metrics' one renderGpuMs. The engine captures them only when launched "
    "with gpu_profile = true in refii.toml; the reply says so otherwise. The same passes "
    "appear on the Tracy timeline as GPU zones and plots.",
)
def gpu(_args):
    return ask({"op": "gpuprofile"})


@tool(
    "refii_lods",
    "The main view's triangles by owning node and by mesh: the LOD level Godot picks for every "
    "visible instance (distance to the instance's box; a MultiMesh batch is ONE instance), the "
    "triangles that costs, and beside it the guest's per-object pick (each copy from its own "
    "transform: perObjectTriangles; from its origin: originTriangles), full detail, and "
    "triangles from surfaces with no coarser level. Read only.",
)
def lods(_args):
    return ask({"op": "lodcensus"}, timeout=30.0)


def _qrenderdoc(install_root):
    for candidate in (
        os.path.join(install_root or "", "bin", "qrenderdoc"),
        shutil.which("qrenderdoc") or "",
    ):
        if candidate and os.path.isfile(candidate):
            return candidate
    return None


@tool(
    "refii_capture",
    "Trigger a RenderDoc frame capture of the running game and return the .rdc path — the "
    "instrument for what the GPU spends per draw and per pass. Needs renderdoc = true in "
    "refii.toml at launch (the launcher arms the Vulkan layer; F12 also captures). With "
    "analyze=true the capture is replayed headlessly through qrenderdoc's embedded Python "
    "(tools/renderdoc/rdc_passes.py) and the reply carries GPU time per render target and "
    "per marker, which takes a minute or so.",
    {
        "analyze": {"type": "boolean", "description": "Replay and time the passes (default false)."},
        "wait": {"type": "integer", "description": "Seconds to wait for the file (default 15)."},
    },
)
def capture(args):
    before = ask({"op": "capture", "list": True})
    if not before.get("ok") or not before.get("armed"):
        return before

    had = len(before.get("captures", []))
    fired = ask({"op": "capture"})
    if not fired.get("ok"):
        return fired

    deadline = time.time() + max(3, min(int(args.get("wait", 15)), 120))
    newest = None
    while time.time() < deadline:
        time.sleep(0.5)
        state = ask({"op": "capture", "list": True})
        captures = state.get("captures", []) if state.get("ok") else []
        if len(captures) > had and not state.get("capturing"):
            newest = captures[-1].get("path")
            if newest and os.path.exists(newest):
                break
    if not newest:
        return {"ok": False, "error": "the capture was triggered but no file appeared — the "
                                      "game must present a frame (unpause it) for it to finish"}

    reply = {"ok": True, "capture": newest, "captures": len(captures)}
    if not args.get("analyze", False):
        return reply

    qrenderdoc = _qrenderdoc(before.get("installRoot", ""))
    if qrenderdoc is None:
        reply["note"] = "analysis skipped: qrenderdoc not found beside the armed install or on PATH"
        return reply

    script = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(
        os.path.abspath(__file__)))), "renderdoc", "rdc_passes.py")
    out_path = newest + ".passes.json"
    env = dict(os.environ, RDC_PATH=newest, RDC_OUT=out_path)
    try:
        subprocess.run([qrenderdoc, "--python", script], env=env, capture_output=True,
                       text=True, timeout=600)
    except subprocess.TimeoutExpired:
        reply["note"] = "analysis timed out after 600 s"
        return reply
    if os.path.exists(out_path):
        import json
        with open(out_path) as handle:
            reply["passes"] = json.load(handle)
        reply["passesFile"] = out_path
    else:
        reply["note"] = "analysis produced no output — run qrenderdoc --python " + script + \
                        " by hand with RDC_PATH set to see why"
    return reply


@tool(
    "refii_perfcsv",
    "Summarize the per-frame CSV the `perf_log_csv` cvar writes (switch it on live with "
    "refii_cvar_set): per-counter mean and max over the last N frames. The render-phase "
    "rule, automated — sample while the phase of interest is on screen.",
    {
        "path": {"type": "string", "description": "CSV path (default: the cvar's current value)."},
        "frames": {"type": "integer", "description": "Last N frames (default 300)."},
    },
)
def perfcsv(args):
    path = str(args.get("path", ""))
    if not path:
        cvars = ask({"op": "cvars", "match": "perf_log_csv"})
        for entry in cvars.get("cvars", []) if cvars.get("ok") else []:
            if entry.get("name") == "perf_log_csv":
                path = entry.get("value", "")
        if not path:
            from ..channel import handshake_info
            info, _ = handshake_info()
            where = os.path.join(str((info or {}).get("logDir") or "<the title's logs folder>"),
                                 "perf.csv")
            return {"ok": False, "error": "perf_log_csv is not set — refii_cvar_set it to a "
                                          f"file path first (hot-reload, no rebuild), e.g. {where}"}
    try:
        with open(path) as file:
            rows = list(csv.DictReader(file))
    except OSError as error:
        return {"ok": False, "error": f"{error} — the game opens the file at its next frame "
                                      "after the cvar is set (its log says `perf_log_csv`); "
                                      "the folder must exist"}
    if not rows:
        return {"ok": False, "error": f"{path} has no frames yet (rows are flushed every 60 "
                                      "frames)"}

    # The columns no writer fills in this build (the `perf` op's `absent`) are left out.
    absent = ask({"op": "perf"}).get("absent") or {}
    take = rows[-max(1, int(args.get("frames", 300))):]
    summary = {}
    for name in take[0]:
        if name in absent:
            continue
        try:
            values = [float(row[name]) for row in take]
        except (ValueError, TypeError):
            continue
        summary[name] = {"mean": round(sum(values) / len(values), 2),
                         "max": round(max(values), 2)}
    return {"ok": True, "path": path, "frames": len(take), "counters": summary,
            "note": "per host frame: each row is one RefiiHostFrameMark"}


@tool(
    "refii_culling",
    "Inspect unified GPU Hi-Z culling telemetry across all 7 categories (Character, Cloth, FX, "
    "Light, Prop, Volumetric, Water), static Hi-Z props/terrain, indirect foliage, volumetrics/mist, "
    "water planar reflections, shadows, and deep behind-wall leak audit; optionally toggle live debug levers.",
    {
        "deepAudit": {"type": "boolean", "description": "Enable/disable 2 Hz behind-wall leak audit and indirect foliage readback."},
        "freezeFreeCam": {"type": "boolean", "description": "Toggle secondary-camera Freeze Culling View."},
        "showBoxes": {"type": "boolean", "description": "Toggle 3D culling debug boxes overlay."},
        "showVisible": {"type": "boolean", "description": "Show visible (blue) debug boxes."},
        "showCulled": {"type": "boolean", "description": "Show culled (green) debug boxes."},
        "showLeaks": {"type": "boolean", "description": "Show behind-wall leak (red) debug boxes."},
        "showLights": {"type": "boolean", "description": "Show light (purple) debug boxes."},
        "boxRangeMetres": {"type": "number", "description": "Range in metres for 3D debug boxes (5..300)."},
        "staticHiZ": {"type": "boolean", "description": "Enable/disable GPU Hi-Z culling of static props and terrain."},
        "indirectFoliage": {"type": "boolean", "description": "Enable/disable GPU indirect foliage culling."},
        "hiZDisable": {"type": "boolean", "description": "Diagnostic bypass of GPU Hi-Z sleeping."},
    },
)
def culling(args):
    request = {"op": "culling"}
    for key in (
        "deepAudit", "freezeFreeCam", "showBoxes", "showVisible", "showCulled",
        "showLeaks", "showLights", "boxRangeMetres", "staticHiZ", "indirectFoliage", "hiZDisable",
    ):
        if key in args and args[key] is not None:
            request[key] = args[key]
    return ask(request)


@tool(
    "refii_flicker",
    "Write the post-fx FLICKER TRAP's frame ring now: the last 48 rendered frames at quarter "
    "resolution, as PNGs under user://flicker, so a one-frame glitch that cannot be "
    "screenshotted by hand can be looked at frame by frame. The ring also writes itself "
    "when the scene's mean luminance jumps between consecutive frames. Armed at launch by "
    "the `postfx_flicker_trap` cvar (a ratio above 1; 2.5 is a good start). The write "
    "happens on the next rendered frame, so `lastDump` names the previous dump on this call "
    "and the new one on the next; the game log's `[postfx] flicker trap` line has the "
    "same path.",
)
def flicker(_args):
    return ask({"op": "flicker"})
