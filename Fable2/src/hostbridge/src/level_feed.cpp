// refii - Fable 2 host bridge level, scenario, layer, loading screen, and render fence feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {

/// The 3D Engine object — the thing state 7's fence is asked about.
///
/// `sub_823881C0` names this thread `"3D Engine"` at 0x823881D8, and the object is 608 bytes
/// (ctor `sub_823877E8`). The chain is a pure memory walk; the guest reaches it through a
/// virtual call whose body `sub_8220C1A0` is just `return *(*(a1 + 12) + 104);`, so nothing has
/// to be CALLED to follow it:
///
///     g      = *(0x83496AB8)
///     Game   = *(g    + 0x0C)
///     P      = *(Game + 0x68)      /* the 8-byte holder, filled at 0x82310CAC */
///     engine = *(P    + 0x04)      /* 823D65CC: lwz r3, 4(r3) off the CALL'S RESULT */
static uint32_t engine_object(const uint8_t* base) {
    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto step = [&](uint32_t at, uint32_t offset) -> uint32_t {
        return (at >= 0x10000u && at < 0xC0000000u) ? u32(at + offset) : 0u;
    };

    uint32_t at = u32(refii::guest::Address(0x83496AB8u));
    at = step(at, 0x0Cu);
    at = step(at, 0x68u);
    at = step(at, 0x04u);
    return (at >= 0x10000u && at < 0xC0000000u) ? at : 0;
}

/// Arms or releases the render fence state 7 waits on, by writing the engine's `+176`.
///
/// THE FENCE, AND WHY THIS IS FOLLOWING THE CONTRACT RATHER THAN POKING. `sub_82387B38` is
/// bound to Lua by the shipped title as **"IsEnginePreLoading"**, with its blocking twin
/// `sub_82387CE0` as **"WaitForEngineToPreLoad"**. State 7 of `CmdLevelChange_Update` polls it
/// (0x823D65D0) and branches to the default case — which does nothing at all — while it is
/// nonzero. The title is asking its renderer whether the renderer has caught up. Godot IS the
/// renderer, and the honest answer while a region is still being built is "no".
///
/// The predicate is `engine+152 <= engine+176 || engine+600`, and it means "the engine's render
/// clock has not yet passed the last posted hand-off". `+152` is that clock, rewritten by the
/// 3D Engine thread every iteration (0x823885A0), and `+600` mirrors `byte_83496E20` the same
/// way (0x823885A4) — writing either is pointless. **`+176` is the one field with a single
/// writer (`sub_82388B48` @0x82388B80) and a single reader (the fence itself)**, and stamping
/// it then waiting is the guest's OWN idiom: `sub_821987B8` case 9 does exactly that at
/// 0x821988F0 / 0x8219892C.
///
/// POLARITY IS THE ONE THING THAT MUST NOT BE WRONG — 1 means BUSY. Held three ways: the spin
/// is `while (sub_82387B38(a1)) SleepEx(0,1)`, the call site does `bne -> default` on nonzero,
/// and the Lua name is a question whose "yes" is 1. Inverted, this deadlocks the title.
///
/// RE-ASSERTED EVERY TICK, because the world's own Update (`sub_8231D288`) stamps `+176` with
/// the real hand-off time as it drains the pending `.engine_level` — a hold written once would
/// be wiped the first time that ran.
///
/// RELEASE WRITES 0.0, not the current clock: the comparison is `<=`, so writing `+152` itself
/// would leave the fence closed.

/// ON by default. `REFII_HOLD_GUEST_FOR_WORLD=0` disables it if it ever misbehaves.
///
/// CAN HOLDING THIS WEDGE THE GUEST? No, and the reasoning is worth keeping because the shape
/// of it says otherwise. `sub_821987B8` runs from the main loop at 0x822771F0 every tick and
/// BEFORE the state machine at 0x82277264, and two of its cases spin on this same predicate —
/// case 9 calls `WaitForEngineToPreLoad` (0x8219892C) after RESTAMPING `+176` with the current
/// time at 0x821988F0, then waits for the render clock `+152` to pass that stamp. Since `+152`
/// comes from `sub_82B6FCE8`, which derives from D3D frame sync, that spin looks unbreakable
/// with no GPU.
///
/// IT IS NOT: the 3D Engine thread keeps its clock running headless — the value climbs steadily
/// in `[guest-fence] submitted=` — so the spin drains on its own.
///
/// What remains is bounded and intended: while WE hold, the spin waits for our release, and we
/// release on every path out of a build — success, failure and teardown. The wait is therefore
/// never longer than our own world build, which is the entire point of the mechanism.
static bool world_build_hold_enabled() {
    static const bool enabled = [] {
        const char* value = std::getenv("REFII_HOLD_GUEST_FOR_WORLD");
        return value == nullptr || value[0] != '0';
    }();
    return enabled;
}

}  // namespace

namespace refii::fable2::bridge {

void apply_world_build_hold(const uint8_t* base) {
    if (!world_build_hold_enabled()) {
        return;
    }

    const uint32_t engine = engine_object(base);
    if (engine == 0) {
        return;
    }

    // 1e30 seconds is far beyond any render clock the title will ever reach, and finite — an
    // infinity here would make the guest's own comparison behave differently under fcmpu.
    const double value = refii_bridge_world_build_pending() != 0 ? 1e30 : 0.0;

    uint64_t bits = 0;
    std::memcpy(&bits, &value, sizeof(bits));
    bits = __builtin_bswap64(bits);
    StoreGuest(const_cast<uint8_t*>(base), engine + 0xB0u, &bits, sizeof(bits));
}

}  // namespace refii::fable2::bridge

namespace {

/// Holds the guest in its own loading screen while Godot builds the region.
///
/// Set it when a build starts and CLEAR IT WHEN THE REGION MOUNTS — including on the failure
/// THE LEVEL CHANGE ITSELF, read off the command the guest queued for it.
///
/// `RefiiHostWorldIsReady` is a good "the world has settled" latch and a BAD "a load has
/// started" one, and the difference is where a host frees its scene. The entity teardown
/// happens in **state 2** — `sub_823D6798` @0x823D5F9C -> `sub_8231CB90` @0x823D6B1C ->
/// `sub_82364698`, which walks every entity, tests bit 0x08 of `entity+0x90` ("destroy on
/// level change"), calls DestroyEntity and then drains the pending list through
/// `sub_822D46C8` — after which the old entities are unlinked and freed. But `game+0x105` is
/// not cleared until **state 3**, at 0x823D60C8, AFTER the blocking load has already returned.
///
/// So there is a window spanning state 2 and all of state 3 where the ready byte still reads 1
/// and the entities it implies are gone. A host that frees on the falling edge of that byte
/// keeps drawing a region whose guest-side entities no longer exist, and reads freed memory to
/// do it. The command's own state word is the honest signal.
///
/// THE QUEUE WALK. Verified from `World_RequestLevelChange` (0x82350B20), which emits the whole
/// chain inline before it queues:
///
///     v19 = *(p + 0x80)                  /* p = *( *(0x83496AB8) + 0x0C ), same base as above */
///     gf  = *(v19 + 4)                   /* the object GameFlow_QueueCommand is called with */
///     sentinel = *(gf + 4)
///     node     = *(sentinel + 4)         /* empty when node == sentinel */
///     cmd      = *(node + 8)
///
/// NOTE THE BASE: the gameflow lives at `p + 0x80`, NOT at `*(0x83496AB8) + 0x80`. One extra
/// hop, and quoting the offset against the wrong base is how this project has shipped a
/// plausible-looking wrong answer before.
///
/// COMMAND FIELDS, from the ctor `sub_823D5620` decompiled in full rather than taken on report:
///
///     *(cmd + 0x00) = &vtbl_CmdLevelChange (0x820AECE8)   <- the identity test
///      cmd + 0x14   = world name     Rep*   /*0x823D5664*/
///      cmd + 0x18   = level name     Rep*   /*0x823D5670*/
///      cmd + 0x1C   = entrance name  Rep*   /*0x823D567C*/
///      cmd + 0x24   = travel type           /*0x823D56B0*/  1 new game, 2 door, 5 teleporter,
///                                                           3/4 fast travel, 16 reload in place
///      cmd + 0x2C   = state, starts at 1    /*0x823D56BC*/  1..9, never 0
///      cmd + 0x32   = fullLoad, starts at 1 /*0x823D56C4*/
///
/// `cmd+0x1C` is the entrance and not a guess: state 5 copies it straight into the live level
/// at 0x823D61EC — `sub_822651A0(*(u32*)(level+4) + 176, cmd + 28)` — and Level+176 is the slot
/// the level ctor seeds with "PlayerStart".
///
/// FULLLOAD IS LOAD-BEARING FOR THE HOST. When `cmd+0x32` is 0 the guest does NOT tear anything
/// down: state 3 takes the `sub_823170C8` branch instead of the blocking load, and
/// `sub_82364698` is not reachable from it at all. That is a reposition inside the RESIDENT
/// level, so a host must leave its scene standing — freeing it there would rebuild a region the
/// guest never unloaded.
///
/// We only ever read a vtable pointer and a few words, so this is polling, not participation.
/// Returns 1 when a level change is at the head of the queue, 0 otherwise.
///
/// Forward-declared because the shared string reader is defined with the other level accessors
/// further down, and this belongs beside `RefiiHostWorldIsReady` — the call it exists to correct.
static bool read_guest_name(const uint8_t* base, uint32_t global, char* out, uint32_t capacity);

/// One guest LHString global to a NUL-terminated ASCII buffer.
///
/// The global holds a REP POINTER, not characters — `sub_821F0240` copies `*a2` and then
/// bumps a refcount at `Rep+12` (0x821F02A4 / 0x821F02B4). Reading the Rep as if it were the
/// text is what made this return empty and skip the world build silently.
///
/// THE REP LAYOUT, decompiled rather than guessed. `sub_82208778` is the whole definition —
/// it is the only thing that ever fills one:
///
///   v7 = alloc((len + 4) & ~3);   *a1 = v7;      // +0x00 = the CHARACTER BUFFER
///   a1[1] = len;                                 // +0x04 = length
///   a1[2] = (2 * ((len + 4) & ~3)) | (a1[2] & 1);// +0x08 = capacity<<1 | flag
///   *(BYTE *)(v7 + len) = 0;                     // NUL, so it is narrow, not UTF-16
///   XMemCpy(*a1, a2, len);                       // one byte per character
///
/// Read the layout, do not probe for it. A heuristic that tries candidate pointers against
/// two encodings and takes whichever comes out printable does not fail loudly when it is
/// wrong — it returns plausible rubbish, and one global read as "TravelRS_Coach", "P ",
/// "Albion" and "Mh" across four consecutive runs.
static bool read_guest_name(const uint8_t* base, uint32_t global, char* out,
                            uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return false;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const uint32_t rep = read32(global);
    if (rep < 0x10000u || rep >= 0xC0000000u) {
        return false;
    }

    const uint32_t chars = read32(rep);
    const uint32_t length = read32(rep + 4u);
    if (chars < 0x10000u || chars >= 0xC0000000u || length == 0u || length >= capacity) {
        out[0] = '\0';
        return false;
    }

    for (uint32_t i = 0; i < length; ++i) {
        const char c = static_cast<char>(GuestByteAt(base, chars + i));

        // A name here is short and printable. Anything else means the Rep was freed or torn
        // under us, and half a name is worse than none.
        if (c < 0x20 || c > 0x7E) {
            out[0] = '\0';
            return false;
        }

        out[i] = c;
    }

    out[length] = '\0';
    return true;
}

/// The world manager, from the one fixed global that reaches it.
///
/// Six hops, and every one of them was quoted out of `sub_823BBA70` (0x823BBA8C onward), which
/// emits the whole chain in seven consecutive instructions. Two other call sites — the savegame
/// loader at 0x82447B44 and the Lua registrar at 0x82458FFC — emit the identical form, which is
/// what a canonical accessor looks like when it has been inlined everywhere.
///
/// NOT CACHED across a level load: the chain is rebuilt, so a stale pointer here is a pointer
/// into a freed object.
static uint32_t world_manager(const uint8_t* base) {
    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const auto step = [&](uint32_t at, uint32_t offset) -> uint32_t {
        if (at < 0x10000u || at >= 0xC0000000u) {
            return 0;
        }
        return u32(at + offset);
    };

    uint32_t at = u32(refii::guest::Address(0x83496AB8u));
    at = step(at, 0x0Cu);
    at = step(at, 0x58u);
    at = step(at, 0x04u);
    at = step(at, 0x08u);
    at = step(at, 0x04u);
    return (at >= 0x10000u && at < 0xC0000000u) ? at : 0;
}
}  // namespace

extern "C" {

/// The render-frame fence the LEVEL LOAD waits on — state 7 of `CmdLevelChange_Update`.
///
/// `CmdLevelChange_Update` (0x823D5AA8) is a nine-state polled machine on `cmd+44`, and
/// every one of its gates fails SILENTLY: it returns each tick, logs nothing, and the load
/// simply never advances. State 7 is the one a host with no GPU has to answer for:
///
///     v83 = mode->vtbl[+16](dword_83496AB8);          /*0x823D65C8*/  -> *(*(a1+12)+104)
///     if (!sub_82387B38(*(v83 + 4))) { *(cmd+44) = 8; }
///
///     int sub_82387B38(int a1) {                       // under the render critical section
///       if (*(double *)(a1 + 152) <= *(double *)(a1 + 176) || *(BYTE *)(a1 + 600))
///         return 1;                                    // BUSY
///       return 0;                                      // idle — the load may proceed
///     }
///
/// A submitted-vs-retired pair plus a busy byte. With nothing retiring frames it answers
/// BUSY forever and the level change parks in state 7. This reports the three values so a
/// run can say which of them is holding, instead of the load being invisible.
///
/// Reads the chain rather than calling the guest's virtual: slot +16 is literally
/// `return *(*(a1 + 12) + 104);`. Fills manager, submitted, DEADLINE, busy, and five
/// discriminator words. Returns 1 when the chain resolved.
///
/// `+176` IS NOT "RETIRED". It has two writers only — the ctor, and `sub_82388B48` under the
/// `+56` critical section — and it is a render DEADLINE BARRIER: "a frame has been requested
/// for time T, stay busy until the render thread passes T". `+152` is the render thread's
/// current frame time. So `+176` sitting still while `+152` climbs past it is the NORMAL
/// resting state, not a stall; it means nobody has posted a new deadline.
REFII_HOST_ABI_EXPORT int RefiiHostGetRenderFence(uint32_t* out_manager, double* out_submitted,
                            double* out_retired, uint32_t* out_busy,
                            uint32_t* out_arms) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const auto read_double = [base](uint32_t at) {
        const uint64_t raw = GuestWord64At(base, at);
        double value = 0.0;
        std::memcpy(&value, &raw, sizeof(value));
        return value;
    };

    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };

    const uint32_t mode = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    if (!plausible(mode)) {
        return 0;
    }

    const uint32_t owner = read32(mode + 12u);
    if (!plausible(owner)) {
        return 0;
    }

    const uint32_t frame = read32(owner + 104u);
    if (!plausible(frame)) {
        return 0;
    }

    // sub_82387B38's argument is *(v83 + 4), not v83.
    const uint32_t manager = read32(frame + 4u);
    if (!plausible(manager)) {
        return 0;
    }

    if (out_manager != nullptr) *out_manager = manager;
    if (out_submitted != nullptr) *out_submitted = read_double(manager + 152u);
    if (out_retired != nullptr) *out_retired = read_double(manager + 176u);
    if (out_busy != nullptr) *out_busy = GuestByteAt(base, manager + 600u);

    // WHICH ARM is holding the load, if any. Reads only — nothing here writes guest memory.
    //
    // The object is the "3D Engine" (0x260 bytes, ctor sub_823877E8), and sub_82387B38 is its
    // own `IsEnginePreLoading` — the name comes from the guest's Lua registration in
    // sub_82387DC0, not from a guess. So state 7 of the level change is literally
    // "while (IsEnginePreLoading()) wait".
    //
    // `+600` carries NO state of its own: sub_82388380 re-copies `byte_83496E20` into it every
    // render-thread iteration (`lbz r30, byte_83496E20` / `stb r30, 0x258(r31)`). That global
    // has exactly ONE writer, sub_82181B68, reachable only from the 3D Engine thread, and it
    // is decided by three arms — none of which touches a present, flip, fence or render
    // callback, so nothing in the producer depends on the GPU.
    //
    // Which arm is holding takes a discriminator, and these five values are it:
    //   view/vector cursor `engine+116` and `engine+124` — both -1 means nothing is
    //     recomputing the flag and it is a STALE 1 (sub_82388040 sets +124 to -1 during the
    //     level load; only a re-submitted view clears it),
    //   `0x83496E34` in 1..4 means the resource-preload arm is holding,
    //   `0x8349FB5C` non-zero means the streamed-texture-residency arm is holding,
    //   `0x83496E20` should equal +600, and a disagreement means the mirror itself is stale.
    //
    // The third arm walks the scene container and TIMES ITSELF OUT, so it cannot hold this
    // forever and is not worth reporting.
    if (out_arms != nullptr) {
        out_arms[0] = read32(manager + 116u);
        out_arms[1] = read32(manager + 124u);
        out_arms[2] = GuestWordAt(base, refii::guest::Address(0x83496E34u));
        out_arms[3] = GuestWordAt(base, refii::guest::Address(0x8349FB5Cu));
        out_arms[4] = GuestByteAt(base, refii::guest::Address(0x83496E20u));
    }

    return 1;
}

/// "The world is loaded and ready", which is NOT the loading screen coming down.
///
/// A byte at `game + 0x105`, where `game = *(u32*)(0x83496AB8 + 0x0C)`. `CmdLevelChange_Update`
/// (0x823D5AA8) clears it when the real load begins (state 3, 0x823D60C8) and sets it when the
/// nine-state machine finishes (state 9, 0x823D6704); the game object's constructor
/// (`sub_82310508`) starts it at 1 — "ready" is the BOOT state, before any world exists.
///
/// It IS read by the guest, at 0x82276E84 in the game tick `sub_82276D10`, which gates work on
/// `+0x104 && +0x105`. An earlier version of this comment claimed it was publish-only with no
/// reader in the image; that was wrong. Polling is still safe because we only ever READ it —
/// but nothing may ever WRITE it from the host, which "publish-only" invited.
///
/// USE IT AS A RISING EDGE ONLY. It is cleared in state 3 AFTER the blocking load returns,
/// while the entity teardown happened back in state 2 — so its falling edge is far too late to
/// free a scene by, and there is a window where it reads 1 with the old entities already gone.
/// `RefiiHostGetLevelChange` carries the command's own state word for that.
///
/// Distinct from `game + 0x104`, "a level change is pending", and from the Lua `IsLevelLoading`,
/// which compares the front gameflow command's type id to 4 and is therefore FALSE during a
/// load-from-save (type 5).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostWorldIsReady(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    uint32_t mode = 0;
    mode = __builtin_bswap32(GuestWordAt(base, refii::guest::Address(0x83496AB8u)));
    mode = __builtin_bswap32(mode);
    if (mode < 0x10000u || mode >= 0xC0000000u) {
        return 0;
    }

    const uint32_t game = GuestWordAt(base, mode + 0x0Cu);
    if (game < 0x10000u || game >= 0xC0000000u) {
        return 0;
    }

    return GuestByteAt(base, game + refii::guest::GameField(0x105u)) != 0 ? 1u : 0u;
}

/// THE ONE SIGNAL THAT COVERS BOTH LOAD PATHS: the world is activated and populated.
///
/// `World + 0xA8`, and it is what `game+0x105` only pretends to be. Set by the activator
/// `sub_823640E0` — `mr r25, r3` then `stb r10(=1), 0xA8(r25)` at **0x8236410C** — and cleared
/// by the world teardown `sub_82364698` at 0x82364ADC, which `World_LoadLevel_Execute` calls
/// through `sub_8231CB90` at the start of every load.
///
/// BOTH PATHS REACH IT, which is the whole point. `sub_82350F80` is the only caller of the
/// activator and has exactly two callers of its own: `CmdLevelChange_Update` state 5
/// (0x823D6210) for travel, and `CmdLoadSaveGame_Update` state 2 (0x823D7920) for a
/// load-from-save. So one poll answers "is the world up" however the guest got there — no
/// per-mechanism special case, and nothing to walk.
///
/// WHY NOT `game+0x105`: it IS written on both paths, but only at the TERMINAL state, behind
/// the render fence and the loading-screen gates (states 4/5 of the save command, 7/8 of the
/// travel one). A Godot-hosted front end may never satisfy those, so it reads false while the
/// world is in fact fully loaded and its entities activated — the load command has finished its
/// work and parked. It also BOOTS AS 1 (game ctor, 0x82310644), so it is only meaningful once
/// it has been seen to go 0.
///
/// WHY NOT `LevelInstance + 0xE0`: it looks ideal — written 1 on both paths right after
/// activation — but it is a CONSUMED one-shot. `sub_8231D288` reads it at 0x8231D2BC and clears
/// it at 0x8231D3D0, conditionally on an entrance string being non-empty. Polling it races the
/// consumer and its lifetime depends on level data.
///
/// OFFSETS, EACH AGAINST ITS OWN BASE, and note this is NOT the object `world_manager()`
/// returns — that one takes `+0x08` then `+0x04` from the same parent, this takes `+0x00`:
///
///     g     = *(0x83496AB8)
///     game  = *(g    + 0x0C)
///     A     = *(game + 0x58)
///     B     = *(A    + 0x04)      /* what sub_82350F80 is called with */
///     World = *(B    + 0x00)      /* what it passes on as sub_823640E0's arg0 */
///     flag  =  (uint8)World[0xA8]
///
/// Every hop is null before `Game_InitDatabases` has run, so each is checked. Returns 0 when
/// the world is down, mid-load, or does not exist yet — all three mean the same thing to a
/// host: do not mount against it.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostWorldIsActive(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t at) {
        return at >= 0x10000u && at < 0xC0000000u;
    };
    const auto step = [&](uint32_t at, uint32_t offset) -> uint32_t {
        return plausible(at) ? u32(at + offset) : 0u;
    };

    uint32_t at = u32(refii::guest::Address(0x83496AB8u));
    at = step(at, 0x0Cu);
    at = step(at, 0x58u);
    at = step(at, 0x04u);
    at = step(at, 0x00u);
    if (!plausible(at)) {
        return 0;
    }

    return GuestByteAt(base, at + 0xA8u) != 0 ? 1u : 0u;
}

/// Describes the gameflow command queue as text, for when a walk of it comes back empty.
///
/// PRINT THE QUEUE RATHER THAN GUESS AT IT AGAIN. When `RefiiHostGetLevelChange` finds nothing
/// the question is always the same — wrong chain, wrong link offset, or genuinely no such
/// command — and each answer costs a run to test. Dumping the nodes and their command vtables
/// settles all three at once, which is how the load-from-save path was found to queue no
/// level-change command at all.
///
/// Writes `<count> node(s): vtable@node ...` and never fails loudly — an empty or unreadable
/// queue is itself the answer.
}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2DescribeGameFlowQueue(char* out, uint32_t capacity) {
    if (out == nullptr || capacity == 0) {
        return 0;
    }

    out[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t at) {
        return at >= 0x10000u && at < 0xC0000000u;
    };
    const auto step = [&](uint32_t at, uint32_t offset) -> uint32_t {
        return plausible(at) ? u32(at + offset) : 0u;
    };

    const uint32_t p = step(u32(refii::guest::Address(0x83496AB8u)), 0x0Cu);
    const uint32_t holder = step(p, 0x80u);
    const uint32_t gameflow = step(holder, 0x04u);

    std::string text;
    char scratch[128];

    std::snprintf(scratch, sizeof(scratch), "p=0x%08X holder=0x%08X gf=0x%08X", p, holder,
                  gameflow);
    text += scratch;

    if (plausible(gameflow)) {
        const uint32_t sentinel = u32(gameflow + 0x04u);
        std::snprintf(scratch, sizeof(scratch), " sentinel=0x%08X", sentinel);
        text += scratch;

        // BOTH LINK DIRECTIONS, because which one walks this ring is exactly what is in doubt.
        // A doubly linked node makes one of them the way forward and the other the way back;
        // printing both costs nothing and settles it in one run instead of one run per guess.
        for (int direction = 0; direction < 2; ++direction) {
            const uint32_t link = direction == 0 ? 0x04u : 0x00u;
            std::snprintf(scratch, sizeof(scratch), " | +%u:", link);
            text += scratch;

            uint32_t node = plausible(sentinel) ? u32(sentinel + link) : 0u;
            for (uint32_t i = 0; i < 8u; ++i) {
                if (!plausible(node) || node == sentinel) {
                    text += node == sentinel ? " <end>" : " <bad>";
                    break;
                }

                const uint32_t command = u32(node + 0x08u);
                std::snprintf(scratch, sizeof(scratch), " [%08X vt=%08X]", command,
                              plausible(command) ? u32(command) : 0u);
                text += scratch;

                if (text.size() + 64u >= capacity) {
                    break;
                }

                node = u32(node + link);
            }
        }
    }

    const size_t copied = text.size() < capacity - 1 ? text.size() : capacity - 1;
    std::memcpy(out, text.data(), copied);
    out[copied] = '\0';
    return 1;
}

}  // namespace refii::fable2::bridge

extern "C" {

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLevelChange(char* world, char* level, char* entrance, uint32_t capacity,
                                 uint32_t* out_state, uint32_t* out_travel_type,
                                 uint32_t* out_full_load) {
    if (out_state != nullptr) *out_state = 0u;
    if (out_travel_type != nullptr) *out_travel_type = 0u;
    if (out_full_load != nullptr) *out_full_load = 0u;

    if (capacity == 0) {
        return 0;
    }

    if (world != nullptr) world[0] = '\0';
    if (level != nullptr) level[0] = '\0';
    if (entrance != nullptr) entrance[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t at) {
        return at >= 0x10000u && at < 0xC0000000u;
    };
    const auto step = [&](uint32_t at, uint32_t offset) -> uint32_t {
        return plausible(at) ? u32(at + offset) : 0u;
    };

    const uint32_t mode = u32(refii::guest::Address(0x83496AB8u));
    const uint32_t p = step(mode, 0x0Cu);
    const uint32_t gameflow = step(step(p, 0x80u), 0x04u);
    if (!plausible(gameflow)) {
        return 0;
    }

    const uint32_t sentinel = u32(gameflow + 0x04u);
    if (!plausible(sentinel)) {
        return 0;
    }

    // WALK THE QUEUE — the level change is not always at the head.
    //
    // Checking only the first node reported "no command in flight" while a level change was
    // very much in flight, and the host then waited for a state that could never arrive.
    // `World_RequestLevelChange` itself queues a SECOND command in front of it: at 0x82350C94
    // it allocates a 24-byte object with vtable `off_820AECA0` and queues that (0x82350CC8)
    // before constructing and queueing the level change (0x82350CF8 / 0x82350D08). Whatever
    // sits at the head is therefore not the command we are looking for.
    //
    // The list is circular through the sentinel, so a node equal to it ends the walk. The step
    // cap is a corruption guard, not a queue-length assumption: a torn `next` pointer would
    // otherwise spin here forever, inside a call the host makes every frame.
    constexpr uint32_t kMaxQueueWalk = 64u;

    uint32_t command = 0;
    uint32_t node = u32(sentinel + 0x04u);
    for (uint32_t step_count = 0; step_count < kMaxQueueWalk; ++step_count) {
        if (!plausible(node) || node == sentinel) {
            break;
        }

        // ONLY CmdLevelChange. 0x820AED0C IS NOT A SECOND FLAVOUR OF IT.
        //
        // The queue dump shows a load-from-save carrying `[vt=820AED0C] [vt=8200247C]
        // [vt=82002914]` and no CmdLevelChange at all, and it is tempting to accept 0x820AED0C
        // too since it sits in the same contiguous run of command vtables. It is NOT the same
        // shape: `Game_InitDatabases` allocates that object with `li r3, 0xC` at 0x823114C8 —
        // **twelve bytes**, holding a vtable at +0, `sub_823DA258` at +4 and one word at +8.
        // Reading `+0x2C` for a state or `+0x14` for a destination off it is thirty bytes past
        // the end of the allocation, and would return whatever the allocator had there.
        //
        // An adjacent vtable is not evidence of a shared layout. The initial load simply has no
        // level-change command to find, and the caller's own fallbacks cover that.
        const uint32_t candidate = u32(node + 0x08u);
        if (plausible(candidate) && u32(candidate) == refii::guest::Address(0x820AECE8u)) {
            command = candidate;
            break;
        }

        // THROUGH +4, which is the link the guest itself follows. `GameFlow_QueueCommand`
        // reaches its node as `*(*(gf + 4) + 4)` and ends on `node == sentinel`, so +4 is the
        // pointer that walks this ring; +0 would be the other direction of a doubly-linked
        // node and is not what any reader in the image uses. The ring is circular either way,
        // so following the guest's own link visits every command.
        node = u32(node + 0x04u);
    }

    if (command == 0) {
        return 0;  // no level change anywhere in the queue
    }

    if (out_state != nullptr) *out_state = u32(command + 0x2Cu);
    if (out_travel_type != nullptr) *out_travel_type = u32(command + 0x24u);
    if (out_full_load != nullptr) *out_full_load = GuestByteAt(base, command + 0x32u) != 0 ? 1u : 0u;

    read_guest_name(base, command + 0x14u, world, capacity);
    read_guest_name(base, command + 0x1Cu, entrance, capacity);
    read_guest_name(base, command + 0x18u, level, capacity);
    return 1;
}

/// How far the guest has got through starting a game, as four globals it maintains itself.
///
/// `Game_InitDatabases` (0x823108B8) is where a New Game actually begins, and it is silent:
/// it neither logs nor sets any progress flag until its very last statement. These four
/// bracket it:
///
///   out[0] `g_GDBManager`   0x83496DA0 — the game-database manager. The front end's Leave
///          NULLS it (`GDBManager_UnloadFilesByTagAndRebuild` then `g_GDBManager = 0` at
///          0x82319BC8) and Game_InitDatabases rebuilds it. Zero after the handover means
///          the databases have been torn down and not yet come back.
///   out[1] `byte_83496A5E`  — set 1 at 0x82311648, the LAST statement of the function.
///   out[2] `dword_83496AB8` — the game mode, built by sub_823130D8.
///   out[3] `dword_83496AC0` — the front-end mode; its own destructor zeroes it at
///          0x8231AA54, so 0 here means the front end is genuinely gone rather than hidden.
///
/// Together they say which side of the handover we are on and whether the databases came
/// back — without which "the guest went quiet" cannot be told apart from "the guest is
/// loading".
REFII_HOST_ABI_EXPORT void RefiiHostGetInitMarkers(uint32_t* out) {
    if (out == nullptr) {
        return;
    }

    for (int i = 0; i < 4; ++i) {
        out[i] = 0;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    out[0] = GuestWordAt(base, refii::guest::Address(0x83496DA0u));
    out[1] = GuestByteAt(base, refii::guest::Address(0x83496A5Eu));
    out[2] = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    out[3] = GuestWordAt(base, refii::guest::Address(0x83496AC0u));
}

/// Fills 4 slots x 6 words: object, capacity, write cursor (+32), write consumed (+36),
/// reader consumed (+64), last read (+24). A zero object means the slot is empty.
REFII_HOST_ABI_EXPORT void RefiiHostGetSceneStreams(uint32_t* out) {
    if (out == nullptr) {
        return;
    }

    for (int i = 0; i < 24; ++i) {
        out[i] = 0;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    for (uint32_t slot = 0; slot < 4u; ++slot) {
        const uint32_t object = GuestWordAt(base, refii::guest::Address(0x8349F9B0u) + slot * 4u);
        if (object < 0x10000u || object >= 0xC0000000u) {
            continue;
        }

        uint32_t* row = out + slot * 6u;
        row[0] = object;
        row[1] = read32(object + 8u);
        row[2] = read32(object + 32u);
        row[3] = read32(object + 36u);
        row[4] = read32(object + 64u);
        row[5] = read32(object + 24u);
    }
}

/// The 15 Hz pacer's own arithmetic — whether `rex_lhGameLoop_Tick` is ticking, and why. From
/// outside, a tick thread parked in a deadlock and one healthily yielding are the same silence.
/// From `sub_82276D10` (loop head 0x82276E78):
///
///     sub_8221EA28(&now);                                  ; 0x8221EA28 is `mftb`
///     seconds = ((double)now - dbl_834970A0) / dbl_834970A8
///     target  = (int)((seconds - resyncTime) * 15.0 + resyncTick)     ; 0x82276EF0
///     *(double*)(game + 0x110) = (double)(target - resyncTick) * (1/15.0) + resyncTime
///     if (target - lastTick <= 0) SwitchToThread();         ; 0x82276F1C -> 0x82277344
///     else <the whole tick body>
///
/// The spin at LR 0x82277348 is the ORDINARY fixed-step yield ("no tick is due yet"). What
/// separates a paced thread from a stuck one is whether `target` is still climbing, and
/// `game + 0x110` is that number in seconds, rewritten EVERY iteration, spin arm included.
///
/// `resyncTime` and `resyncTick` live in registers and cannot be read from here, so the two
/// globals the seconds derive from are reported instead. A zero divisor at `dbl_834970A8`
/// makes `seconds` infinite and `fctiwz` saturate; a NaN parks the comparison on the spin arm.
///
/// `0x83497124` is a SLOT INDEX, not a count: `Render_FrameCompletionCallback` (0x82B90160)
/// publishes it with `extrwi r3, r4, 1, 26` / `xori r10, r3, 1`, one bit, so it is 0 or 1. The
/// completed count is a field of the record it names,
/// `*(u32*)(0x83491D98 + 24*index + 0x10)`.
///
/// Read-only, and every value is one aligned load. <paramref name="words"/> takes 8:
///
///     [0] the game-loop object, or 0 when there is not one
///     [1] game+0x104 — the in-game simulation gate
///     [2] game+0x105 — the world-ready gate
///     [3] presented   (0x83497120)
///     [4] frame-sync slot INDEX (0x83497124), 0 or 1
///     [5] completed   (records + 24*index + 0x10)
///     [6] that slot's reader lock (+0x14)
///     [7] the app-object quit byte the loop's own continuation predicate reads
///
/// <paramref name="values"/> takes 3: sim time (game+0x110), then the timebase epoch and
/// ticks-per-second the seconds are derived from.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetGameLoopPacer(uint32_t* words, uint32_t word_capacity,
                                                        double* values, uint32_t value_capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto word = [&](uint32_t index, uint32_t value) {
        if (words != nullptr && index < word_capacity) {
            words[index] = value;
        }
    };
    const auto real = [&](uint32_t index, double value) {
        if (values != nullptr && index < value_capacity) {
            values[index] = value;
        }
    };
    // The guest stores a double high word first, the same way its `stfd` leaves it.
    const auto read_double = [base](uint32_t at) {
        const uint64_t bits = (static_cast<uint64_t>(GuestWordAt(base, at)) << 32) |
                              GuestWordAt(base, at + 4u);
        double out = 0.0;
        std::memcpy(&out, &bits, sizeof(out));
        return out;
    };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    for (uint32_t i = 0; i < 11u; ++i) word(i, 0u);
    for (uint32_t i = 0; i < 5u; ++i) real(i, 0.0);

    real(1, read_double(refii::guest::Address(0x834970A0u)));
    real(2, read_double(refii::guest::Address(0x834970A8u)));

    // The GUI manager's update gate and the presentation clock. `sub_821A1140` runs the
    // gameplan update — advancing every timeline and draining every presentation's event queue
    // — only while `byte_83319409 && *(u8*)(GUI+0x65)` (registered players) and the game state
    // is not 7; it then sets `GUI+0x64` (the DoString window). A presentation's root time block
    // is at `pres+852` (`{+0 time ms, +4 duration, +8 offset, +12 pauseTime, +16 flags}`); `+0`
    // is absolute milliseconds and advances ~1000 per second while the manager updates.
    {
        // The enable byte is a global: read it whether or not the in-game manager exists, or a
        // front-end sample reports "update off" for a byte that is 1 from image load.
        word(9, GuestByteAt(base, refii::guest::Address(0x83319409u)));
        const uint32_t gui = GuestWordAt(base, refii::guest::Address(0x83496B08u));
        if (plausible(gui)) {
            word(8, GuestByteAt(base, gui + 0x65u));
            word(10, GuestByteAt(base, gui + 0x64u));

            const uint32_t hud = GuestWordAt(base, gui + 32u);
            const uint32_t hud_pres = plausible(hud) ? GuestWordAt(base, hud + 4u) : 0u;
            if (plausible(hud_pres)) {
                real(3, static_cast<double>(GuestWordAt(base, hud_pres + 852u)));
            }

            const uint32_t manager = GuestWordAt(base, gui + 56u);
            const uint32_t screen_pres = plausible(manager) ? GuestWordAt(base, manager + refii::guest::ScreenManagerField(156u)) : 0u;
            if (plausible(screen_pres)) {
                real(4, static_cast<double>(GuestWordAt(base, screen_pres + 852u)));
            }
        }
    }

    word(3, GuestWordAt(base, refii::guest::Address(0x83497120u)));

    // The index first, then the record it names — never a fixed address: the callback
    // ping-pongs the slot on every completion.
    const uint32_t index = GuestWordAt(base, refii::guest::Address(0x83497124u));
    word(4, index);
    if (index < 2u) {
        const uint32_t record = refii::guest::Address(0x83491D98u) + index * 24u;
        word(5, GuestWordAt(base, record + 0x10u));
        word(6, GuestWordAt(base, record + 0x14u));
    }

    // The loop's continuation predicate is `app->vtbl[0x10]()` == `*(u8*)(app + 44) == 0`
    // (`sub_82185868`). Non-zero means the loop was asked to end, not that it is stuck.
    const uint32_t app = GuestWordAt(base, refii::guest::Address(0x8349E9ECu));
    if (plausible(app)) {
        word(7, GuestByteAt(base, app + 44u));
    }

    const uint32_t game_root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    if (!plausible(game_root)) {
        return 0;
    }
    const uint32_t game = GuestWordAt(base, game_root + 12u);
    if (!plausible(game)) {
        return 0;
    }

    word(0, game);
    word(1, GuestByteAt(base, game + refii::guest::GameField(0x104u)));
    word(2, GuestByteAt(base, game + refii::guest::GameField(0x105u)));
    real(0, read_double(game + 0x110u));

    return game;
}

/// Where the guest is going. `sub_82379628` — the sole new-game entry — writes these before
/// it latches the mode change, into four CONSECUTIVE globals:
///
///     g_StartWorldName    = "Albion"                 0x83497584
///     g_StartLevelName    = "BWSSlums"               0x83497588
///     g_StartScenarioName = "DefaultScenario"        0x8349758C   (0x8237972C)
///     g_StartEntranceName = "QC010_ChildhoodStart"   0x83497590
///
/// WHERE THE GUEST ACTUALLY IS — as opposed to where a New Game asked it to go.
///
/// This reads the standing World and Level instead, which is mechanism-independent: new game,
/// load-save, door, teleporter, fast travel and network join all land here through the single
/// `World_LoadLevel_Execute` (0x8231C608) -> Level ctor (0x82354228) path.
///
/// OFFSETS, EACH AGAINST ITS OWN BASE, verified in the decompile rather than taken on report:
///
///     world = world_manager(base)   // despite the name this IS the World: the helper's last
///                                   // two hops are *(mgr+8) then +4, which is exactly the
///                                   // `*(*(a1+8)+4)` that 0x82350B64 dereferences
///       world + 0x14  -> Rep, world name    (written by `sub_822651A0(a1+20, a2)` @0x8231C664)
///       world + 0x24  -> holder; *(holder+4) = Level
///     level + 0xAC -> Rep, level name       (`sub_821F0240(a1+172, a3)` @0x823542E0)
///     level + 0xB0 -> Rep, entrance name    (ctor seeds it "PlayerStart" @0x823542F4; state 5
///                                            of CmdLevelChange_Update overwrites it)
///     level + 0xB4 =  u32 key               (`*(a1+180) = a2`, and the caller passes
///                                            `World_ComputeWorldLevelFnv1Key(a1,a2,a3)`)
///
/// THE KEY IS THE THING TO POLL. It is one aligned dword that changes on exactly the
/// transitions that reload a level, so a host can compare it frame to frame without parsing a
/// string or caring which mechanism moved the player. The names are for humans and for
/// resolving the region; the key is the edge.
///
/// `out_key` receives it. Returns 1 when a level is standing, 0 when none is — which is the
/// ordinary state before the first load and during the window when the old Level has been
/// released and the new one not yet constructed.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCurrentLevel(char* world, char* level, char* entrance, uint32_t capacity,
                                  uint32_t* out_key) {
    if (out_key != nullptr) {
        *out_key = 0u;
    }

    if (capacity == 0) {
        return 0;
    }

    if (world != nullptr) world[0] = '\0';
    if (level != nullptr) level[0] = '\0';
    if (entrance != nullptr) entrance[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const uint32_t world_object = world_manager(base);
    if (world_object == 0) {
        return 0;
    }

    const uint32_t holder = u32(world_object + 0x24u);
    if (holder < 0x10000u || holder >= 0xC0000000u) {
        return 0;  // no level standing
    }

    const uint32_t level_object = u32(holder + 4u);
    if (level_object < 0x10000u || level_object >= 0xC0000000u) {
        return 0;
    }

    if (out_key != nullptr) {
        *out_key = u32(level_object + 0xB4u);
    }

    read_guest_name(base, world_object + 0x14u, world, capacity);
    read_guest_name(base, level_object + 0xB0u, entrance, capacity);

    // The LEVEL name is the one a caller cannot proceed without, so it decides the result.
    return read_guest_name(base, level_object + 0xACu, level, capacity) ? 1 : 0;
}

/// The scenario the guest is ACTUALLY in, for the level it currently has loaded.
///
/// This is the live answer, where RefiiHostGetStartScenario is only the value a new game began
/// with. `Layers.ActivateScenario` rewrites it and reloads the level, so a quest advancing the
/// story changes which map and which placements the level has.
///
/// The lookup is the guest's own: the level caches its FNV-1 key at level+180, and the scenario
/// map is a vector of {u32 key, LHString name} at worldMgr+88..+92. THE SORT IS LAZY — worldMgr
/// +101 is a dirty flag and `sub_82321228` only sorts when it is set, so a host polling between
/// an insert and the flush must scan linearly or it will silently miss the entry it wants.
REFII_HOST_ABI_EXPORT int RefiiHostGetActiveScenario(char* scenario, uint32_t capacity) {
    if (scenario == nullptr || capacity == 0) {
        return 0;
    }

    scenario[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const uint32_t wm = world_manager(base);
    if (wm == 0) {
        return 0;
    }

    const uint32_t holder = u32(wm + 36u);
    if (holder < 0x10000u || holder >= 0xC0000000u) {
        return 0;  // no level loaded
    }

    const uint32_t level = u32(holder + 4u);
    if (level < 0x10000u || level >= 0xC0000000u) {
        return 0;
    }

    const uint32_t key = u32(level + 180u);
    const uint32_t first = u32(wm + 88u);
    const uint32_t last = u32(wm + 92u);
    if (first < 0x10000u || last < first || ((last - first) % 8u) != 0u) {
        return 0;
    }

    // Linear either way. The vector is at most a few dozen entries, and a binary search that is
    // wrong when the dirty flag is set is worse than a scan that is always right.
    for (uint32_t at = first; at + 8u <= last; at += 8u) {
        if (u32(at) != key) {
            continue;
        }

        return read_guest_name(base, at + 4u, scenario, capacity) ? 1 : 0;
    }

    return 0;
}

/// The FNV-1 hashes of the layers the guest currently has active.
///
/// Layers gate ENTITY INSTANTIATION — the `.engine_level` marks elements AlwaysOn or
/// InitiallyOn and `Layers.ActivateLayer` turns the rest on — so a host that places everything
/// it finds will place things the guest has not.
///
/// The container is an MSVC `std::list<uint32_t>`, which the overflow guard gives away by
/// raising "list<T> too long" (`sub_82322878`). worldMgr+60 is the _Myproxy and reads as a
/// perfectly plausible pointer; the head is +64 and the size is +68. Nodes are 12 bytes,
/// {_Next, _Prev, u32 hash}.
///
/// There is a SECOND identically shaped list at worldMgr+72; it is not this one and its meaning
/// is unproven.
///
/// Returns how many hashes were written. Hashes are FNV-1 over the layer name's EXACT bytes —
/// no lowercasing and no separator normalisation, unlike the world+level key.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetActiveLayers(uint32_t* out, uint32_t capacity) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto u32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const uint32_t wm = world_manager(base);
    if (wm == 0) {
        return 0;
    }

    const uint32_t head = u32(wm + 64u);
    if (head < 0x10000u || head >= 0xC0000000u) {
        return 0;
    }

    const uint32_t size = u32(wm + 68u);
    if (size > 4096u) {
        return 0;  // not a list we recognise
    }

    uint32_t written = 0;
    uint32_t node = u32(head);
    for (uint32_t guard = 0; guard <= size + 8u; ++guard) {
        if (node == head || node < 0x10000u || node >= 0xC0000000u) {
            break;
        }

        if (out != nullptr && written < capacity) {
            out[written] = u32(node + 8u);
        }

        ++written;
        node = u32(node);
    }

    return written;
}

/// THE SCENARIO, which is what actually picks the map.
///
/// `Level_BuildDataWorldsFilePath` (0x8250EED0) builds
/// `Data\Worlds\<World>\<Level>\<Scenario>\<Scenario>.list` and the loader takes every
/// .ghf that manifest names — `Level_LoadHeightfieldGhfEntry` (0x8250ECE0) does no filtering
/// of its own. So a level with five heightfields has five scenarios, and without this value a
/// host has to guess which one; picking by name order put a childhood entrance in chapter 2's
/// Bowerstone, which reads as the wrong season because the seasons ARE the scenarios.
///
/// This returns the START scenario. The LIVE one is a world-manager map keyed by
/// FNV-1(world + level) that Lua's `Layers.ActivateScenario` writes, and it is not exposed
/// yet — so this is right for a new game and stale once a quest moves the story on.
REFII_HOST_ABI_EXPORT int RefiiHostGetStartScenario(char* scenario, uint32_t capacity) {
    if (scenario == nullptr || capacity == 0) {
        return 0;
    }

    scenario[0] = '\0';

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    const uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    return read_guest_name(base, refii::guest::Address(0x8349758Cu), scenario, capacity) ? 1 : 0;
}

}  // extern "C"
