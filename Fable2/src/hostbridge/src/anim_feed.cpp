// refii - Fable 2 host bridge animation, skeleton, pose, and morph feeds.

#include "fable2_bridge_internal.h"

#define REFII_ANIM_LEAF_WORDS 12u
#define REFII_BONE_MORPH_WORDS 7u

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {

/// EVERY RIG ANIMATES. The guest's per-frame animation loop `sub_8220D1B8` skips an entity
/// whose visibility predicate `sub_822142E8(comp3, radius)` fails, and that predicate is a
/// cone test against the guest's own 4:3 camera (`sub_82294468`, `g_WidescreenMode` = 0),
/// refreshed every fourth frame. Godot draws a wider view, so characters at its edges stood
/// in their init pose — the skeleton reference copied LOCAL at component init — and walked
/// about in it. The predicate's first line is `if (*(BYTE*)(comp3 + 202)) return 1;`
/// (0x82214308): the shipped `SetAsAlwaysInView` script property. Set on every live entity
/// that has the component; the guest then evaluates and converts each frame.
uint32_t g_always_in_view_set = 0;

static void KeepAnimatedInView(uint8_t* base, uint32_t entity) {
    constexpr uint8_t kVisibilityId = 3u;
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    if (((read32(entity + 0x24u) >> kVisibilityId) & 1u) == 0u) {
        return;
    }

    // `EntityComponent` checks the presence bitmask first and re-checks the id after the
    // accelerator hop, so a table being rebuilt on another thread cannot hand back a
    // different component.
    const uint32_t component = EntityComponent(base, entity, kVisibilityId);

    if (!plausible(component)) {
        return;
    }

    // The radius at +40 is a finite positive float on this component (ctor default 10000);
    // anything else is not the component and is left alone.
    const uint32_t radius_bits = read32(component + 40u);
    float radius;
    std::memcpy(&radius, &radius_bits, sizeof(radius));
    if (!(radius > 0.0f) || !std::isfinite(radius)) {
        return;
    }

    if (read8(component + 202u) != 0u) {
        return;
    }

    const uint8_t one = 1u;
    StoreGuest(base, component + 202u, &one, sizeof(one));
    ++g_always_in_view_set;
}

/// Whether the guest's physics owns this entity's bones this tick: the ragdoll object reached as
/// `sub_8220A700` reaches it (entity+0x7C -> slot 23 -> `sub_8220A610`), enabled, in mode 3 or 4.
///
/// Modes 3 and 4 only — the readback's own test, at both of its sites:
///     8220ab88  lwz r11, 0x20(r?) / cmpwi 4 / cmpwi 3      ; sub_8220A700 gates the copy
///     8257dc24  lwz r11, 0x20(r29); cmpwi cr6, r11, 4 / 3  ; sub_8257DBC0 gates it again
/// Mode 2 ("SetKeyframed") is the opposite direction: the branch at 0x822053A0 that takes 2
/// and 3 together pushes the animation into the bodies (`sub_8227D920` / `sub_828C8D18`) and
/// never writes a bone back.
///
/// The host cannot call a guest virtual; slot 23 is `sub_828D4110` = `lwz r3,0x20(r3); blr`,
/// so `*(P+0x20)` is the same read. The vtable test on the ragdoll (0x820067F8, from its
/// constructor) is stricter than the guest's slot-2 predicate and fails closed.
static bool EntityPhysicsOwnsPose(const uint8_t* base, uint32_t entity) {
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };
    const uint32_t kRagdollVtable = refii::guest::Address(0x820067F8u);
    if (!plausible(entity)) {
        return false;
    }

    constexpr uint32_t kGuestImageBase = 0x82000000u;
    constexpr uint32_t kGuestImageLimit = kGuestImageBase + 0x01600000u;

    const uint32_t navigator = GuestWordAt(base, entity + 0x7Cu);
    if (!plausible(navigator) || (navigator & 3u) != 0u) {
        return false;
    }
    const uint32_t nav_vt = GuestWordAt(base, navigator);
    if (nav_vt < kGuestImageBase || nav_vt >= kGuestImageLimit || (nav_vt & 3u) != 0u) {
        return false;
    }
    const uint32_t slot23 = GuestWordAt(base, nav_vt + (23u * 4u));
    if (slot23 < kGuestImageBase || slot23 >= kGuestImageLimit || (slot23 & 3u) != 0u ||
        GuestWordAt(base, slot23) != 0x80630020u ||
        GuestWordAt(base, slot23 + 4u) != 0x4E800020u) {
        return false;
    }
    const uint32_t proxy = GuestWordAt(base, navigator + 0x20u);
    if (!plausible(proxy) || (proxy & 3u) != 0u) {
        return false;
    }

    const uint32_t begin = GuestWordAt(base, proxy + 8u);
    const uint32_t end = GuestWordAt(base, proxy + 12u);
    if (!plausible(begin) || end < begin || (end - begin) > 8u * 64u || ((end - begin) % 8u) != 0u) {
        return false;
    }

    for (uint32_t at = begin; at < end; at += 8u) {
        const uint32_t ragdoll = GuestWordAt(base, at);
        if (!plausible(ragdoll) || GuestWordAt(base, ragdoll) != kRagdollVtable) {
            continue;
        }

        const uint32_t mode = GuestWordAt(base, ragdoll + 0x20u);
        return GuestByteAt(base, ragdoll + 0x24u) != 0u && (mode == 3u || mode == 4u);
    }

    return false;
}

/// THE CLIP A LINKED ANIMATION PLAYS — component 191, as `sub_8253B608` evaluates it — written as
/// one anim-state leaf (REFII_ANIM_LEAF_WORDS words), or 0 when the guest would pose nothing.
/// See the caller for the chain.
static uint32_t EntityLinkedAnimLeaf(const uint8_t* base, uint32_t entity, uint32_t* out) {
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto readf = [read32](uint32_t at) -> float {
        const uint32_t raw = read32(at);
        float value;
        std::memcpy(&value, &raw, sizeof(value));
        return value;
    };

    const uint32_t linked = EntityComponent(base, entity, 191u);
    if (!plausible(linked)) {
        return 0u;
    }

    // `sub_82173E38(comp191+12)`: the control block at +16, whose first word is the entity.
    const uint32_t control = read32(linked + 16u);
    const uint32_t source = plausible(control) ? read32(control) : 0u;
    if (!plausible(source) || (GuestByteAt(base, source + 144u) & 0x40u) == 0u) {
        return 0u;
    }

    const uint32_t controller = EntityComponent(base, source, 19u);
    if (!plausible(controller)) {
        return 0u;
    }

    // `sub_82232070`: type 0 is the leaf; 1 takes +28 at t >= 0.5 else +24; 3 and 4 take +24;
    // anything else has no dominant leaf.
    const auto dominant = [&](uint32_t node) -> uint32_t {
        for (int depth = 0; depth < 32 && plausible(node); ++depth) {
            switch (read32(node + 20u)) {
                case 0u:
                    return node;
                case 1u:
                    node = read32(node + (readf(node + 32u) >= 0.5f ? 28u : 24u));
                    break;
                case 3u:
                case 4u:
                    node = read32(node + 24u);
                    break;
                default:
                    return 0u;
            }
        }
        return 0u;
    };

    uint32_t leaf = 0u;
    bool from_tree = false;
    float time = 0.0f;
    float previous = 0.0f;
    const uint32_t tree = read32(controller + 156u);
    if (plausible(tree)) {
        leaf = dominant(tree);
        if (leaf == 0u) {
            return 0u;
        }
        // `LHTiming_GetTime() - comp19+164 + leaf+32` (0x8253b7ec..0x8253b800): seconds since the
        // tree's receipt, run on from the leaf's current time.
        const auto read_double = [&](uint32_t at) {
            const uint64_t bits = (static_cast<uint64_t>(read32(at)) << 32) | read32(at + 4u);
            double value = 0.0;
            std::memcpy(&value, &bits, sizeof(value));
            return value;
        };
        const double time_base = read_double(refii::guest::Address(0x834970A0u));
        const double frequency = read_double(refii::guest::Address(0x834970A8u));
        if (!std::isfinite(frequency) || frequency <= 0.0 || !std::isfinite(time_base)) {
            return 0u;
        }
        const double now = (static_cast<double>(refii_bridge_rex_query_guest_tick_count()) - time_base) / frequency;
        const float current = readf(leaf + 32u);
        float step = current - readf(leaf + 28u);
        if (!(step > 0.0f) || !std::isfinite(step)) {
            step = 1.0f / 15.0f;
        }
        time = static_cast<float>(now - readf(controller + 164u)) + current;
        previous = time - step;
        from_tree = true;
    } else {
        // `sub_822013A8`: the live record (state +28 != 2) of highest priority (+8).
        const uint32_t sentinel = read32(controller + 100u);
        const uint32_t size = read32(controller + 104u);
        if (!plausible(sentinel) || size == 0u || size > 64u) {
            return 0u;
        }
        uint32_t winner = 0u;
        int32_t best = -1;
        uint32_t node = read32(sentinel);
        for (uint32_t i = 0u; i < size && plausible(node) && node != sentinel; ++i) {
            const uint32_t record = read32(node + 8u);
            node = read32(node);
            if (!plausible(record) || read32(record + 28u) == 2u) {
                continue;
            }
            const int32_t priority = static_cast<int32_t>(read32(record + 8u));
            if (priority >= best) {
                best = priority;
                winner = record;
            }
        }
        leaf = winner != 0u ? dominant(read32(winner + 36u)) : 0u;
        if (leaf == 0u) {
            return 0u;
        }
        time = readf(leaf + 32u);
        previous = readf(leaf + 28u);
    }

    if (!std::isfinite(time) || !std::isfinite(previous)) {
        return 0u;
    }

    // comp191's map (`std::map` head at +28): lower_bound on node+12, then an exact match.
    const uint32_t source_key = read32(leaf + 24u);
    const uint32_t head = read32(linked + 28u);
    if (!plausible(head)) {
        return 0u;
    }
    uint32_t found = head;
    uint32_t at = read32(head + 4u);
    for (int steps = 0; steps < 64 && plausible(at) && GuestByteAt(base, at + 21u) == 0u; ++steps) {
        if (read32(at + 12u) >= source_key) {
            found = at;
            at = read32(at);
        } else {
            at = read32(at + 8u);
        }
    }
    if (found == head || source_key < read32(found + 12u)) {
        return 0u;
    }
    const uint32_t key = read32(found + 16u);
    if (key == 0u) {
        return 0u;
    }

    const float one = 1.0f;
    uint32_t one_bits;
    std::memcpy(&one_bits, &one, sizeof(one_bits));
    std::memcpy(&out[1], &time, sizeof(out[1]));
    std::memcpy(&out[2], &previous, sizeof(out[2]));
    out[0] = key;
    out[3] = one_bits;
    // Looping (`stb 1` into the stack node's +36), and flagged as a network extrapolation when the
    // time ran on from a receipt, so the host does not read a stalled pair as a cut.
    // Flag 16 marks this as the sole winner leaf.
    out[4] = 1u | (from_tree ? 8u : 0u) | 16u;
    // The leaf's identity: the linked component, never a record uid of the rig.
    out[5] = linked;
    out[6] = 0u;
    out[7] = 0u;
    out[8] = 0u;
    out[9] = 0xFFFFFFFFu;
    out[10] = one_bits;
    out[11] = one_bits;
    return 1u;
}

static uint32_t EntityAnimStateWalk(uint8_t* base, uint32_t entity, uint32_t* out_words, uint32_t word_capacity,
                                    uint32_t* out_flags, uint32_t* out_post_op_words, uint32_t post_op_capacity,
                                    uint16_t* out_post_op_count, uint8_t* out_has_post_op_header,
                                    bool* out_post_op_truncated) {
    if (out_flags != nullptr) {
        *out_flags = 0u;
    }
    if (out_post_op_count != nullptr) {
        *out_post_op_count = 0u;
    }
    if (out_has_post_op_header != nullptr) {
        *out_has_post_op_header = 0u;
    }
    if (out_post_op_truncated != nullptr) {
        *out_post_op_truncated = false;
    }
    if (base == nullptr || out_words == nullptr || word_capacity < REFII_ANIM_LEAF_WORDS) {
        return 0u;
    }
    // The same bound `EntityComponent` enforces (below 0xC0000000), so the walk-stats split
    // agrees with the fetch.
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };
    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) -> uint8_t { return GuestByteAt(base, at); };
    const auto readf = [read32](uint32_t at) -> float {
        const uint32_t raw = read32(at);
        float value;
        std::memcpy(&value, &raw, sizeof(value));
        return value;
    };
    if (!plausible(entity)) {
        return 0u;
    }
    const auto component = [&](uint32_t id) -> uint32_t {
        const uint32_t word = read32(entity + 0x24u + ((id / 32u) * 4u));
        if (((word >> (id % 32u)) & 1u) == 0u) {
            return 0u;
        }
        return EntityComponent(base, entity, id);
    };

    // Why a rig has no clips, counted by cause: no component-19 bit, component unresolved, or
    // controller found (with `empty_list` for an empty leaf list).
    auto& stats = refii::hostcore::SharedAnimWalkCounters();
    const uint32_t present_word = read32(entity + 0x24u);
    if (((present_word >> 19u) & 1u) == 0u) {
        const uint32_t linked = EntityLinkedAnimLeaf(base, entity, out_words);
        if (linked != 0u) {
            if (out_flags != nullptr && EntityPhysicsOwnsPose(base, entity)) {
                *out_flags = 8u;
            }
            if (stats.enabled.load(std::memory_order_relaxed)) {
                stats.linked.fetch_add(1u, std::memory_order_relaxed);
            }
            return linked;
        }
        if (stats.enabled.load(std::memory_order_relaxed)) {
            stats.no_component_bit.fetch_add(1u, std::memory_order_relaxed);
        }
        return 0u;
    }

    const uint32_t controller = component(19u);
    if (!plausible(controller)) {
        if (stats.enabled.load(std::memory_order_relaxed)) {
            stats.component_unresolved.fetch_add(1u, std::memory_order_relaxed);
        }
        return 0u;
    }

    if (stats.enabled.load(std::memory_order_relaxed)) {
        stats.controller_found.fetch_add(1u, std::memory_order_relaxed);
    }
    // FLAG 1 IS THE GUEST'S BONE-COUNT TIER, NOT AN ACTIVE FLAG. `comp19+148` is 1 or 3:
    // `sub_821F2688` sets 3 when the rig is within its LOD radius (`comp6+220`, 10 m by
    // default) and recently visible, else 1, and `sub_8220D1B8` (0x8220D684) then SKIPS the
    // guest's own pose update for a tier-1 non-hero rig — its list at +96 stays live and is
    // read here regardless. The 360 froze far rigs; we hold the clips and need not.
    uint32_t flags = 0u;
    if (read32(controller + 148u) == 3u) {
        flags |= 1u;
    }
    // Flag 4 carries no information and is kept only so the bit numbering does not move: the
    // constructor `sub_82562CC8` writes 1 to `comp19+576` on every controller
    // (`stb r25, 0x240(r31)`) and its only other accessors are a plain getter and setter.
    // Do not gate anything on it.
    if (read8(controller + 576u) != 0u) {
        flags |= 4u;
    }
    // FLAG 8: THE POSE IS PHYSICS'S, NOT THE LIST'S. Havok writes the finished pose into
    // comp6+44 and a host that keeps folding clips over it blows the body apart — an
    // electrocuted bandit coming to pieces.
    //
    // THIS DID NOT USE TO READ THE RAGDOLL AT ALL. It tested bit 2 of the spatial component's
    // word at comp3+144, and that was wrong twice over. First the width: `sub_82204FF0` loads
    // it with `lwz r11, 0x90(r10)` at 0x8220525C, a 32-BIT WORD, so on the big-endian guest
    // value-bit 2 lives at byte +147 and a raw byte read of +144 takes the MSB and can never
    // see it — measured, the fallback counter sat at exactly 0 over 444,813 clip-driven
    // frames. Second, and worse, that bit is not a physics flag: the branch at 0x82205268
    // skips the pose update when it is CLEAR, so it means "pose this skeleton this frame", an
    // ENABLE that is true for nearly every animated rig. Correcting only the width would have
    // handed every character to the pose feed and stopped all authored animation.
    //
    // The real state is the ragdoll object's mode, and only 3 and 4 hand the bones to physics
    // — see `EntityPhysicsOwnsPose` for the chain and the readback's own test.
    if (EntityPhysicsOwnsPose(base, entity)) {
        flags |= 8u;
    }
    if (out_flags != nullptr) {
        *out_flags = flags;
    }

    uint32_t aim_on = 0u;
    uint32_t look_on = 0u;
    uint32_t post_op_written = 0u;
    uint32_t post_ops = 0u;
    bool collect_post_ops = false;
    if (out_post_op_words != nullptr && post_op_capacity >= 13u && ((present_word >> 6u) & 1u) != 0u) {
        const uint32_t mesh = EntityComponent(base, entity, 6u);
        const uint32_t skeleton = plausible(mesh) ? read32(mesh + 148u) : 0u;
        if (plausible(skeleton)) {
            uint8_t skel_hdr[47]{};
            CopyGuest(base, skeleton + 57u, skel_hdr, sizeof(skel_hdr));
            aim_on = skel_hdr[0];
            look_on = skel_hdr[1];
            out_post_op_words[0] = aim_on;
            out_post_op_words[1] = look_on;
            for (uint32_t i = 0u; i < 5u; ++i) {
                uint32_t w = 0u;
                std::memcpy(&w, skel_hdr + 3u + (4u * i), sizeof(w));
                out_post_op_words[2u + i] = __builtin_bswap32(w);
            }
            for (uint32_t i = 0u; i < 6u; ++i) {
                uint32_t w = 0u;
                std::memcpy(&w, skel_hdr + 23u + (4u * i), sizeof(w));
                out_post_op_words[7u + i] = __builtin_bswap32(w);
            }
            post_op_written = 13u;
            if (out_has_post_op_header != nullptr) {
                *out_has_post_op_header = 1u;
            }
            // Early-out all post-op traversal when skeleton+57 (aim) and skeleton+58 (look) are both off.
            collect_post_ops = (aim_on != 0u || look_on != 0u);
        }
    }

    const uint32_t max_leaves = word_capacity / REFII_ANIM_LEAF_WORDS;
    uint32_t leaves = 0u;
    uint32_t ramp_in_bits = 0u;
    uint32_t ramp_out_bits = 0u;
    // The record's stated weight pair (+0x18 previous, +0x14 current), carried unscaled onto
    // every leaf of that record: the guest's crossfade factor uses the record's own values,
    // while the tree factors below scale the leaf's share.
    uint32_t record_prev_bits = 0u;
    uint32_t record_cur_bits = 0u;
    const auto ramp_seconds = [&](uint32_t ramp) -> uint32_t {
        if (!plausible(ramp)) {
            return 0u;
        }
        const float step = readf(ramp + 4u);
        float seconds = step > 1e-6f && std::isfinite(step) ? 1.0f / (step * 15.0f) : 0.0f;
        if (!(seconds > 0.0f) || seconds > 5.0f) {
            seconds = 0.0f;
        }
        uint32_t bits;
        std::memcpy(&bits, &seconds, sizeof(bits));
        return bits;
    };

    // Flatten one tree, depth-first, bounded against a torn read.
    struct Frame {
        uint32_t node;
        float weight;
        bool additive;
        uint32_t mask;  // the nearest type-4 mask node above this one, 0 when none
    };
    Frame stack[64];
    bool overlay_list = false;
    uint32_t priority_mask = 0u;
    // A REPLICA'S CLIP TIME IS A WALL-CLOCK EXTRAPOLATION, NOT THE NODE'S PAIR. The tree at
    // +156 arrives from the host (`sub_825657C8`, net messages 174/175) with each leaf's
    // `+28`/`+32` as the host's last graph step, and those words change only when the next
    // packet lands — every 100 ms for a nearby rig whose clips changed, 500 ms when they did
    // not. The guest's own sampler does not read them as a per-tick pair: `sub_82563B78`
    // (0x82563c04..0x82563c48) computes
    //     alpha = (((double)mftb - dbl_834970A0) / dbl_834970A8 - comp19+164) * 15.0
    // and samples `lerp(+28, +32, alpha)`, so the clip runs on in 1/15 s steps of the guest's
    // clock between packets (`+164` is the receipt time, `LHTiming_GetTime` at receipt). Read
    // as a pair, the leaf stood still for 100 ms and jumped — every rig but the local hero on
    // a client at ten frames a second. Stated here as the guest samples it: the current time
    // at alpha and the previous one a whole alpha step back. The animator folds a pair once
    // per GAME tick (`Engine_TickClock.GuestGameTick`, 15 Hz, `dword_83319650`) and alpha
    // advances by exactly 1.0 per game tick, so the previous value must be one graph step
    // back for consecutive folds to join; half a step read as a re-time every tick and cut
    // the timeline on each (run 2026-10-07 20:31: the joiner's town slid without animating).
    // A looping pair that wrapped (`+32 < +28`) keeps the guest's own step, 1/15 s.
    bool net_extrapolate = false;
    float net_alpha = 0.0f;
    const auto emit_post_op = [&](uint32_t kind, uint32_t post_rec, uint32_t uid, uint32_t rec_weight_bits) {
        if (!collect_post_ops || !plausible(post_rec)) {
            return;
        }
        const uint32_t bones = kind == 0u ? 5u : 6u;
        const uint32_t words = 5u + (4u * bones);
        if (post_op_written + words > post_op_capacity) {
            if (out_post_op_truncated != nullptr) {
                *out_post_op_truncated = true;
            }
            return;
        }
        uint32_t raw_post[4u + (4u * 6u)]{};
        CopyGuest(base, post_rec, raw_post, static_cast<size_t>(4u + (4u * bones)) * sizeof(uint32_t));
        out_post_op_words[post_op_written++] = uid;
        out_post_op_words[post_op_written++] = kind;
        out_post_op_words[post_op_written++] = __builtin_bswap32(raw_post[0]);
        out_post_op_words[post_op_written++] = __builtin_bswap32(raw_post[1]);
        out_post_op_words[post_op_written++] = rec_weight_bits;
        for (uint32_t k = 0u; k < (4u * bones); ++k) {
            out_post_op_words[post_op_written++] = __builtin_bswap32(raw_post[4u + k]);
        }
        ++post_ops;
    };

    const auto flatten = [&](uint32_t root, float weight, uint32_t priority, uint32_t track, uint32_t uid,
                             bool is_winner = false, bool is_runner = false) {
        int depth = 0;
        stack[depth++] = Frame{root, weight, false, 0u};
        int steps = 0;
        while (depth > 0 && leaves < max_leaves && ++steps < 512) {
            const Frame frame = stack[--depth];
            if (!plausible(frame.node)) {
                continue;
            }
            if (collect_post_ops) {
                if (aim_on != 0u) {
                    emit_post_op(0u, read32(frame.node + 8u), uid, record_cur_bits);
                }
                if (look_on != 0u) {
                    emit_post_op(1u, read32(frame.node + 12u), uid, record_cur_bits);
                }
            }
            const uint32_t type = read32(frame.node + 20u);
            const auto push = [&](uint32_t child, float w, bool add, uint32_t mask) {
                if (depth < 64 && plausible(child)) {
                    stack[depth++] = Frame{child, w, add, mask};
                }
            };
            switch (type) {
                case 0u: {
                    uint32_t* out = out_words + (leaves * REFII_ANIM_LEAF_WORDS);
                    out[0] = read32(frame.node + 24u);
                    out[1] = read32(frame.node + 32u);
                    out[2] = read32(frame.node + 28u);
                    if (net_extrapolate) {
                        const float prev = readf(frame.node + 28u);
                        const float cur = readf(frame.node + 32u);
                        float step = cur - prev;
                        if (!(step > 0.0f) || !std::isfinite(step)) {
                            step = 1.0f / 15.0f;
                        }
                        const float sampled = cur + step * (net_alpha - 1.0f);
                        const float before = sampled - step;
                        if (std::isfinite(sampled) && std::isfinite(before)) {
                            std::memcpy(&out[1], &sampled, sizeof(out[1]));
                            std::memcpy(&out[2], &before, sizeof(out[2]));
                        }
                    }
                    uint32_t weight_bits;
                    std::memcpy(&weight_bits, &frame.weight, sizeof(weight_bits));
                    out[3] = weight_bits;
                    // Bit 3: the times are the packet-alpha extrapolation above, whose
                    // continuity tick to tick is NOT stated (the receipt is an arrival time, and
                    // this read lands anywhere in the frame); the animator keeps its own timeline
                    // for such a clip and converges on these values.
                    // Bits 4 & 5 (16 & 32): explicit winner and runner flags from the guest's pick.
                    out[4] = (read8(frame.node + 36u) != 0u ? 1u : 0u) | (frame.additive ? 2u : 0u) |
                             (overlay_list ? 4u : 0u) | (net_extrapolate ? 8u : 0u) |
                             (is_winner ? 16u : 0u) | (is_runner ? 32u : 0u) |
                             ((priority & 0xFFu) << 8) | ((track & 0xFFu) << 16);
                    out[5] = uid;
                    out[6] = ramp_in_bits;
                    out[7] = ramp_out_bits;
                    out[8] = frame.mask;
                    out[9] = priority_mask;
                    out[10] = record_prev_bits;
                    out[11] = record_cur_bits;
                    ++leaves;
                    break;
                }
                case 1u:
                case 6u: {
                    float t = readf(frame.node + 32u);
                    if (!std::isfinite(t)) {
                        t = 0.0f;
                    }
                    t = std::clamp(t, 0.0f, 1.0f);
                    if (type == 6u) {
                        t = t * t * (3.0f - 2.0f * t);
                    }
                    // Match `Engine_Animation_EvalBlendNode` (`0x822DC980` lines 484..519):
                    // when `min(t, 1 - t) * weight <= 0.0001f`, the guest prunes the zero-weight
                    // branch and evaluates only `node + 28` (`t >= 0.5f`) or `node + 24` (`t < 0.5f`).
                    // Emitting dead `weight = 0` leaves after a footstep crossfade reaches `t = 1.0`
                    // kept stale footstep channels and slot indices alive on the host.
                    if (std::min(t, 1.0f - t) * frame.weight <= 0.0001f) {
                        if (t >= 0.5f) {
                            push(read32(frame.node + 28u), frame.weight, frame.additive, frame.mask);
                        } else {
                            push(read32(frame.node + 24u), frame.weight, frame.additive, frame.mask);
                        }
                    } else {
                        push(read32(frame.node + 24u), frame.weight * (1.0f - t), frame.additive, frame.mask);
                        push(read32(frame.node + 28u), frame.weight * t, frame.additive, frame.mask);
                    }
                    break;
                }
                case 2u: {
                    const uint32_t begin = read32(frame.node + 28u);
                    const uint32_t end = read32(frame.node + 32u);
                    if (!plausible(begin) || end < begin || end - begin > 4u * 64u) {
                        break;
                    }
                    float total = 0.0f;
                    for (uint32_t at = begin; at + 4u <= end; at += 4u) {
                        const uint32_t child = read32(at);
                        if (plausible(child)) {
                            total += readf(child + 16u);
                        }
                    }
                    for (uint32_t at = begin; at + 4u <= end; at += 4u) {
                        const uint32_t child = read32(at);
                        if (plausible(child)) {
                            const float w = readf(child + 16u);
                            const float cw = total > 1e-6f ? frame.weight * (w / total) : 0.0f;
                            if (cw > 1e-5f) {
                                push(child, cw, frame.additive, frame.mask);
                            }
                        }
                    }
                    break;
                }
                case 3u: {
                    const uint32_t base_child = read32(frame.node + 28u);
                    const uint32_t layer = read32(frame.node + 24u);
                    push(base_child, frame.weight, frame.additive, frame.mask);
                    if (plausible(layer)) {
                        const bool same_clip_leaf =
                            base_child == layer ||
                            (plausible(base_child) && read32(base_child + 20u) == 0u &&
                             read32(layer + 20u) == 0u &&
                             read32(base_child + 24u) == read32(layer + 24u));
                        float node_w = readf(frame.node + 16u);
                        if (!std::isfinite(node_w)) {
                            node_w = 1.0f;
                        }
                        node_w = std::clamp(node_w, 0.0f, 1.0f);
                        float layer_w = readf(layer + 16u);
                        if (!std::isfinite(layer_w)) {
                            layer_w = 1.0f;
                        }
                        layer_w = std::clamp(layer_w, 0.0f, 1.0f);
                        const float effective_w = frame.weight * node_w * layer_w;
                        if (!same_clip_leaf && effective_w > 1e-4f) {
                            push(layer, effective_w, true, frame.mask);
                        }
                    }
                    break;
                }
                case 4u:
                    // THE MASK NODE (`sub_82761CE8`): +24 child, +28 skeleton id, +36..+40 one
                    // byte per live bone. Its child's leaves carry this node so the host can
                    // fetch the bytes (RefiiHostGetAnimMask) and composite per bone.
                    push(read32(frame.node + 24u), frame.weight, frame.additive, frame.node);
                    break;
                case 5u:
                    // `Engine_Animation_EvalBlendNode` (`0x822DC980` at `0x822DD404`):
                    // Type-5 is the Delta Subtraction node (`pose(+28) (-) ref(+24)` via `0x82B72F50`),
                    // which sets `*out_is_additive = 1`.
                    push(read32(frame.node + 28u), frame.weight, true, frame.mask);
                    break;
                default:
                    break;
            }
        }
    };

    const auto walk_list = [&](uint32_t list, bool overlay) {
        const uint32_t sentinel = read32(list + 4u);
        const uint32_t size = read32(list + 8u);
        if (!plausible(sentinel) || size == 0u || size > 64u) {
            return;
        }

        // Walk the guest linked list once and cache valid record pointers on the stack so
        // winner/runner selection and flattening never re-traverse guest list nodes.
        uint32_t records[64];
        uint32_t record_count = 0u;
        uint32_t node = read32(sentinel);
        for (uint32_t i = 0u; i < size && plausible(node) && node != sentinel; ++i) {
            const uint32_t record = read32(node + 8u);
            node = read32(node);
            if (plausible(record)) {
                records[record_count++] = record;
            }
        }
        if (record_count == 0u) {
            return;
        }

        // One primary wins: the guest's own pick.
        //
        // `sub_822013A8` walks this list, skips records whose state (+28) is 2, and keeps the
        // highest priority (+8) with a strict `>` (0x82201464), returning that single record.
        // It walks backward (`lwz r8, 4(r10)` at 0x82201434 takes _Prev), so the record nearest
        // the tail wins a tie; `>=` on a forward walk is the same pick. `sub_82211660` folds only
        // that record (`sub_82229960(a2, &out, v7, alpha)`), or installs its tree outright when
        // its priority is 128.
        //
        // The runner-up is also exported: the guest crossfades the winner against it by the
        // winner's weight.
        uint32_t winner = 0u;
        int32_t winner_priority = -1;
        uint32_t runner_up = 0u;
        float runner_up_weight = 0.0f;
        bool winner_is_fading = false;
        if (!overlay) {
            for (uint32_t i = 0u; i < record_count; ++i) {
                const uint32_t record = records[i];
                if (read32(record + 28u) == 2u) {
                    continue;
                }
                const int32_t priority = static_cast<int32_t>(read32(record + 8u));
                if (priority >= winner_priority) {
                    winner_priority = priority;
                    winner = record;
                }
            }

            // Fallback when every active primary record is in state 2 (fading out), e.g., a
            // Balverine finishing CombatStrafeRight (w=0.60, prevW=0.73) before the next combat
            // record is pushed: elect the strongest fading primary so the host keeps driving
            // the clip smoothly instead of seeing an empty list and snapping to raw guest bones.
            if (winner == 0u) {
                float best_fading_weight = 1e-4f;
                for (uint32_t i = 0u; i < record_count; ++i) {
                    const uint32_t record = records[i];
                    const float w = readf(record + 20u);
                    if (w >= best_fading_weight) {
                        best_fading_weight = w;
                        winner = record;
                        winner_is_fading = true;
                    }
                }
            }

            // The runner-up must clear 1e-4 to exist at all (0x82238070..0x82238074); below that
            // `sub_82237F90` emits nothing and the winner is used alone.
            if (winner != 0u && record_count > 1u) {
                for (uint32_t i = 0u; i < record_count; ++i) {
                    const uint32_t record = records[i];
                    // No state filter here, matching the guest: the runner-up scan `sub_82237F90`
                    // (0x82237FD8..0x82238048) excludes only the winner's node and never tests +0x1C.
                    // It ranks by +0x14 alone, forward with a strict `>`, so the first record wins
                    // equal weights.
                    if (record == winner) {
                        continue;
                    }
                    const float other = readf(record + 20u);
                    if (other > runner_up_weight) {
                        runner_up_weight = other;
                        runner_up = record;
                    }
                }
                if (runner_up_weight <= 1e-4f) {
                    runner_up = 0u;
                }
            }
        }

        for (uint32_t i = 0u; i < record_count; ++i) {
            const uint32_t record = records[i];
            if (!overlay && record != winner && record != runner_up) {
                continue;
            }
            const uint32_t state = read32(record + 28u);
            if (state == 2u && !overlay && record != runner_up && !(winner_is_fading && record == winner)) {
                continue;
            }
            const uint32_t exported_prio = read32(record + 8u);
            const uint32_t rec_track = read32(record + 12u);
            const float weight = readf(record + 20u);
            if (weight <= 1e-4f) {
                if (!overlay && record == winner) {
                    // Retain winner even if cur weight is 0.0f on its opening tick,
                    // so the host registers the channel and folds runner_up -> winner.
                } else {
                    continue;
                }
            }
            record_prev_bits = read32(record + 24u);
            record_cur_bits = read32(record + 20u);
            ramp_in_bits = ramp_seconds(read32(record + 40u));
            ramp_out_bits = ramp_seconds(read32(record + 48u));
            overlay_list = overlay;
            priority_mask = read32(record + 16u);

            const bool is_winner = !overlay && record == winner;
            const bool is_runner = !overlay && record == runner_up;
            flatten(read32(record + 36u), weight <= 1e-4f ? 1e-4f : weight, exported_prio, rec_track, read32(record + 32u),
                    is_winner, is_runner);
        }
    };

    // THE GUEST'S OWN CHOICE OF ROOT (`sub_82208D70` 0x82208DB4): the tree at +156 plays when
    // it exists and either the layer list is empty or its highest priority is below 128;
    // otherwise the layer lists play. Same node types either way.
    const uint32_t root = read32(controller + 156u);
    const bool list_empty = read32(controller + 104u) == 0u;
    const bool root_wins = plausible(root) &&
                           (list_empty || static_cast<int32_t>(read32(controller + 604u)) < 128);
    if (root_wins) {
        ramp_in_bits = 0u;
        ramp_out_bits = 0u;
        overlay_list = false;
        priority_mask = 0xFFFFFFFFu;
        // The +156 tree is not a record and has no weight pair; it plays whole.
        record_prev_bits = 0x3F800000u;
        record_cur_bits = 0x3F800000u;
        // The guest's own alpha for this tree (see the note above `flatten`). `mftb` in
        // recompiled code is the payload's tick count, refii_bridge_rex_query_guest_tick_count —
        // the VIRTUAL tick under the driven time base, never the SDK's real
        // `Clock::QueryGuestTickCount`, which runs ahead by however far the world lags real
        // time (17 s on a joiner, 2026-10-20: every replica rig stated clip times far ahead and
        // jumping, so bodies slid under poses held on random frames). The two doubles are
        // LHTiming's base and frequency, stored high word first. A packet landing mid-walk re-bases +164 and
        // swaps the tree, so a walk whose receipt moved is done once more with the new one.
        const auto read_double = [&](uint32_t at) {
            const uint64_t bits = (static_cast<uint64_t>(read32(at)) << 32) | read32(at + 4u);
            double out = 0.0;
            std::memcpy(&out, &bits, sizeof(out));
            return out;
        };
        const double time_base = read_double(refii::guest::Address(0x834970A0u));
        const double frequency = read_double(refii::guest::Address(0x834970A8u));
        for (int attempt = 0; attempt < 2; ++attempt) {
            leaves = 0u;
            if (collect_post_ops) {
                post_op_written = 13u;
                post_ops = 0u;
                if (out_post_op_truncated != nullptr) {
                    *out_post_op_truncated = false;
                }
            }
            net_extrapolate = false;
            const float receipt = readf(controller + 164u);
            if (std::isfinite(frequency) && frequency > 0.0 && std::isfinite(time_base) &&
                std::isfinite(receipt)) {
                const double now = static_cast<double>(refii_bridge_rex_query_guest_tick_count());
                const double alpha = ((now - time_base) / frequency - receipt) * 15.0;
                // Bounded against a stale receipt: a minute of extrapolation is a tree the
                // host stopped sending, not a clip to run on.
                if (std::isfinite(alpha) && alpha > -1.0 && alpha < 15.0 * 60.0) {
                    net_extrapolate = true;
                    net_alpha = static_cast<float>(alpha);
                }
            }
            flatten(read32(controller + 156u), 1.0f, 0u, 0u, 0u, true, false);
            if (readf(controller + 164u) == receipt) {
                break;
            }
        }
        // The overlay list's records are LOCAL per-tick pairs; only the +156 tree is sampled
        // by the packet alpha.
        net_extrapolate = false;
        walk_list(controller + 108u, true);
        if (out_post_op_count != nullptr) {
            *out_post_op_count = static_cast<uint16_t>(post_ops);
        }
        return leaves;
    }

    walk_list(controller + 96u, false);
    walk_list(controller + 108u, true);
    if (leaves == 0u && stats.enabled.load(std::memory_order_relaxed)) {
        stats.empty_list.fetch_add(1u, std::memory_order_relaxed);
    }

    if (out_post_op_count != nullptr) {
        *out_post_op_count = static_cast<uint16_t>(post_ops);
    }
    return leaves;
}

/// One live character's SKELETON POSE, so Godot can drive a Skeleton3D from the guest.
///
/// The placement feed puts a prop where the guest says it is; this is the rest of what a
/// CHARACTER needs. Like the placement read it calls no guest code — the pose the animation
/// system evaluated is left in a stable, component-owned heap array, and we copy it out.
///
/// WHERE IT IS. The animated-mesh component is id 6 (`CECGraphicAppearanceAnimatedMesh`),
/// and it owns a vector of 48-byte bone transforms at comp+0x2C: begin +0x30, end +0x34, so
/// the bone count is `(end - begin) / 48`.
///
/// WHY THAT ARRAY AND NOT THE POSE OBJECT AT comp+0x24. Both exist and only one is the live
/// finished pose. `sub_821F2C78` XMemCpys the freshly evaluated pose INTO comp+0x30 —
/// `XMemCpy(*(a1+48), *(a2+4), 48 * ((*(a1+52) - *(a1+48)) / 48))` — and its caller
/// `sub_8257D8B8` then runs `sub_821F57D0(*(a1+48), *(a1+148), a1+112, 0)` to turn it from
/// local into MODEL space in place, stamps `*(a1+20) = 2` and sets the dirty byte at
/// `*(a1+228)`. So this array is per-frame, and by the time the frame is over it is already
/// object-space: no parent walk on our side.
///
/// `comp+0x14` STATES the space — 1 local, 2 model — and it is returned rather than assumed.
/// A pose read mid-update is local, and silently treating those bones as model-space is the
/// kind of plausible-and-wrong result that reads as a rigging bug.
///
/// ELEMENT LAYOUT, 48 bytes: quaternion at +0 (w in lane 3), translation at +0x10, scale at
/// +0x20. NOTE this is NOT Havok's order — `hkQsTransform` is translation first, and the two
/// are the same size, so one reader cannot serve both.
///
/// The PARENT table comes from the skeleton at comp+0x94: entries of 8 bytes between
/// skel+0x2C and skel+0x30, parent index (-1 for a root) in the first dword. Bones are
/// ordered parent-before-child.
///
/// Fills 12 floats per bone and one parent index per bone. Returns the bone count, or 0 when
/// the entity carries no animated mesh — which is the common case and not an error.
static uint32_t RefiiHostReadEntityRig(uint32_t entity, float* out_transforms,
                                       int32_t* out_parents, uint32_t max_bones,
                                       uint32_t* out_space, uint32_t* out_torn, bool rest);

/// The shared body of the two rig reads above.
///
/// One implementation, because the only difference between them is WHICH 48-byte array on
/// the same component they take — the entity walk, the component lookup, the bounds checks
/// and the parent table are identical, and two copies of that would be two things to keep
/// in agreement.
static uint32_t RefiiHostReadEntityRig(uint32_t entity, float* out_transforms,
                                       int32_t* out_parents, uint32_t max_bones,
                                       uint32_t* out_space, uint32_t* out_torn, bool rest) {
    constexpr uint8_t kAnimatedMeshId = 6u;

    if (out_space != nullptr) {
        *out_space = 0u;
    }

    // Clean by default: every path that returns without reaching the snapshot returns no
    // bones at all, and "torn" must not read as true for a rig that was never read.
    if (out_torn != nullptr) {
        *out_torn = 0u;
    }

    if (out_transforms == nullptr || out_parents == nullptr || max_bones == 0u) {
        return 0u;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };
    if (!plausible(entity)) {
        return 0u;
    }

    // Same component lookup the model-hash read uses: the id bitmask gates it, the
    // accelerator resolves it in one step, and the linear scan is the fallback for an
    // entity that has not built one.
    if (((read32(entity + 0x24u) >> kAnimatedMeshId) & 1u) == 0u) {
        return 0u;
    }

    const uint32_t component = EntityComponent(base, entity, kAnimatedMeshId);

    if (!plausible(component)) {
        return 0u;
    }

    // The parent table is the skeleton's, and it has to agree with whichever array we read
    // or the two are describing different rigs.
    const uint32_t skeleton = read32(component + 0x94u);
    if (!plausible(skeleton)) {
        return 0u;
    }

    // The live pose hangs off the COMPONENT; the rest pose off the SKELETON. Same element
    // size, same bone order, different owner — and quoting one against the other's base is
    // exactly the mistake that has cost this project a shipped-wrong offset before.
    // The live pose is the published block, not the component's working array.
    //
    // `sub_821FF010` is the guest's publish: it allocates a fresh block (`sub_821F5C18`),
    // XMemCpy's the finished pose into it, applies the attachment override, and swaps it into
    // the shared_ptr at `comp+0x24`. The attachment override at `comp+0x3C`/`+0x40` is written
    // into the published copy only (`821ff0e0`..`821ff11c`), and the published block is never
    // rewritten in place, unlike `comp+0x30`.
    //
    // Layout: holder = `*(comp+0x24)` (a shared_ptr's px), block = `*holder`, bone buffer =
    // `*(block+0x10)`, and `block+8` is the skeleton identity tag every render consumer checks
    // against `skel+0x14`. The count is the publisher's own — `(skel+0x30 - skel+0x2C) >> 3` —
    // not `block+0xC`, which nothing in the image reads.
    //
    // Falls back to the working array: a component publishes only through `sub_821F56F8`, and
    // `sub_8257D8B8` poses without ever calling it, so a block is not guaranteed to exist.
    uint32_t pose = 0u;
    uint32_t pose_end = 0u;
    uint32_t holder = 0u;
    uint32_t published = 0u;
    bool from_block = false;

    // A ragdoll's pose exists only at the end of the tick, and only in the working array.
    //
    // The publish runs twice per tick for an active ragdoll. `sub_8220D1B8` publishes the clip
    // pose unconditionally (`8220dbe8 .. bl sub_821F56F8` @0x8220dbf0); Havok steps; then
    // `sub_8220A700` copies the bodies over the array (`sub_8257DBC0` @0x8220abd8), stamps
    // `comp+0x10 := 2` (`8257dc94 stw r11,0x10(r31)`) and publishes again (@0x8220ad48). The
    // guest draws after the second; an asynchronous reader can see the first.
    //
    // So a physics-owned rig reads `comp+0x30` and only while `comp+0x10 == 2`. `sub_821F2C78`
    // stamps 1 when it copies the next clip pose in, so 2 brackets the physics result; the one
    // window it lags (the XMemCpy before that stamp) leaves a local-space array, which the
    // double read or the host's space vote refuses.
    const bool physics = !rest && EntityPhysicsOwnsPose(base, entity);

    if (!rest && !physics) {
        holder = read32(component + 0x24u);
        if (plausible(holder)) {
            published = read32(holder);
            if (plausible(published) && read32(published + 8u) == read32(skeleton + 0x14u)) {
                const uint32_t buffer = read32(published + 0x10u);
                const uint32_t table_begin = read32(skeleton + 0x2Cu);
                const uint32_t table_finish = read32(skeleton + 0x30u);
                if (plausible(buffer) && table_finish > table_begin) {
                    pose = buffer;
                    pose_end = buffer + (((table_finish - table_begin) >> 3) * 48u);
                    from_block = true;
                }
            }
        }
    }

    if (!from_block) {
        pose = rest ? read32(skeleton + 0x90u) : read32(component + 0x30u);
        pose_end = rest ? read32(skeleton + 0x94u) : read32(component + 0x34u);
    }

    if (!plausible(pose) || pose_end <= pose) {
        return 0u;  // sized but never filled — the character has not been posed yet
    }

    uint32_t bones = (pose_end - pose) / 48u;
    if (bones > max_bones) {
        bones = max_bones;
    }

    const uint32_t bone_table = read32(skeleton + 0x2Cu);
    const uint32_t bone_table_end = read32(skeleton + 0x30u);
    if (!plausible(bone_table) || bone_table_end <= bone_table ||
        (bone_table_end - bone_table) / 8u < bones) {
        return 0u;
    }

    // A COHERENT SNAPSHOT, because the guest rewrites this array underneath us.
    //
    // The guest publishes each finished pose into a fresh block and swaps it into the
    // shared_ptr at `comp+0x24` (`sub_821FF010` -> `sub_821F5C18`); its own renderer keeps the
    // last two and interpolates between them (`sub_8222E2B8`, blocks at
    // `renderObj+0x200`/`+0x204`). `comp+0x30` itself is rewritten in place — `sub_821F2C78`
    // XMemCpy's the pose in, modifiers mutate it, and `sub_821F57D0` converts it to model space
    // bone by bone over the same memory — so the fallback path below reads it twice.
    //
    // AND A TORN RIG IS NOT A SMALL ERROR. During `sub_821F57D0` the array holds two
    // different SPACES at once — bones behind its cursor are model-space, bones ahead of it
    // are still parent-relative. Read then, part of the skeleton is interpreted in the wrong
    // space entirely, which is a character exploding for one frame rather than a bone being
    // slightly stale.
    //
    // NEITHER MARKER THE COMPONENT CARRIES CAN GATE THIS, and both fail the same way. The
    // flag at `comp+0x14` is stamped to 1 at the TAIL of `sub_821F2C78` (0x821F2F7C), so it
    // still reads 2 from the previous frame for the whole duration of the memcpy — a flag
    // check would accept exactly the tear it exists to catch. `dword_83319650` trails the
    // entire world update, so it does not move during one either. A marker that lags its own
    // payload is worse than no marker, because it reports confidence it has not earned.
    //
    // So: read the payload twice and require the two to agree, which assumes nothing about
    // either marker. This is what `RefiiHostGetCamera` already does for the same reason. An
    // idle character memcpy'd back to identical values compares equal, and that is correct —
    // identical bytes are not torn in any sense that matters.
    constexpr uint32_t kMaxSnapshotBones = 256u;
    if (bones > kMaxSnapshotBones) {
        bones = kMaxSnapshotBones;
    }

    static thread_local uint8_t first[kMaxSnapshotBones * 48u];
    static thread_local uint8_t second[kMaxSnapshotBones * 48u];
    const size_t span = (size_t)bones * 48u;

    const uint32_t latch_before = physics ? read32(component + 0x10u) : 2u;
    bool coherent = false;
    if (from_block) {
        // The holder's pointer is the generation counter. The publisher never writes a block in
        // place, so the copy can only be spoiled by a swap; an unchanged holder after the copy
        // proves the block was current for the whole read.
        for (int attempt = 0; attempt < 4 && !coherent; ++attempt) {
            CopyGuest(base, pose, first, span);
            coherent = read32(holder) == published;
            if (!coherent) {
                published = read32(holder);
                if (!plausible(published) ||
                    read32(published + 8u) != read32(skeleton + 0x14u)) {
                    return 0u;  // the rig changed skeletons mid-read; nothing to draw
                }

                pose = read32(published + 0x10u);
                if (!plausible(pose)) {
                    return 0u;
                }
            }
        }
    } else if (rest) {
        // The rest pose at `skeleton+0x90` is immutable bind data; a single guarded copy suffices.
        CopyGuest(base, pose, first, span);
        coherent = true;
    } else {
        // The working array at `comp+0x30` is rewritten in place, and during `sub_821F57D0` it
        // holds two different spaces at once. No generation to lean on: read it twice and
        // require agreement. Reached for physics rigs and components that never publish.
        for (int attempt = 0; attempt < 4 && !coherent; ++attempt) {
            CopyGuest(base, pose, first, span);
            CopyGuest(base, pose, second, span);
            coherent = std::memcmp(first, second, span) == 0;
        }
    }

    if (physics && (latch_before != 2u || read32(component + 0x10u) != 2u)) {
        coherent = false;  // mid-tick: the array holds this tick's clip pose, not the bodies
    }

    // REPORTED, NOT HIDDEN. A caller that knows the read was torn can hold last frame's pose
    // for that entity, which is always better than drawing a rig assembled from two of them.
    // Swallowing it here would leave the host unable to tell a stale pose from a broken one.
    if (out_torn != nullptr) {
        *out_torn = coherent ? 0u : 1u;
    }

    // 12 big-endian floats per bone; the parent index is the first word of each 8-byte
    // bone-table entry. The table is read in one guarded copy, not one per bone.
    rex::memory::copy_and_swap_32_unaligned(out_transforms, first, (size_t)bones * 12u);

    static thread_local uint8_t table[kMaxSnapshotBones * 8u];
    CopyGuest(base, bone_table, table, (size_t)bones * 8u);
    for (uint32_t i = 0u; i < bones; ++i) {
        uint32_t parent = 0u;
        std::memcpy(&parent, table + (i * 8u), sizeof(parent));
        out_parents[i] = (int32_t)__builtin_bswap32(parent);
    }

    if (out_space != nullptr) {
        *out_space = read32(component + 0x14u);
    }

    return bones;
}

}  // namespace

extern "C" {
/// THE POST-FOLD AIM AND LOOK. After evaluating any animation node (`sub_822DC980`, the tail
/// past the type switch) the guest rewrites two bone chains: when the skeleton's aim flag
/// (+57) is set and the node carries a record at +8, each of the 5 bones listed at
/// skeleton+60 is blended (`sub_822D9738`) from its folded rotation toward a per-bone target
/// quaternion in the record (16 bytes each from +16) by the record's weight (+4) in the
/// record's mode (+0); when the look flag (+58) is set and the node carries a record at +12,
/// the same for the 6 bones at skeleton+80. The targets are the guest's IK solve — the head
/// turning to the hero, the arm aiming a gun — stated per tick; the host takes them as
/// data and applies the same blend after its own fold. The skeleton object is comp6+148.
///
/// Out words: [0] aim flag, [1] look flag, [2..6] aim bones, [7..12] look bones (guest
/// indices), then per op: [record uid, kind (0 aim, 1 look), mode, weight bits, record weight
/// bits, then 4 words per bone (x y z w bits) for 5 or 6 bones]. Returns the op count; the
/// header is always written when the entity has a skeleton.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAnimPostOps(uint32_t entity, uint32_t* out_words,
                                                       uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < 13u) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const auto read32 = [&](uint32_t at) { return GuestWordAt(base, at); };
    const auto read8 = [&](uint32_t at) { return GuestByteAt(base, at); };
    const auto readf = [&](uint32_t at) {
        const uint32_t bits = read32(at);
        float value = 0.0f;
        std::memcpy(&value, &bits, sizeof(float));
        return value;
    };
    if (!plausible(entity)) {
        return 0u;
    }
    const uint32_t mesh = EntityComponent(base, entity, 6u);
    const uint32_t controller = EntityComponent(base, entity, 19u);
    if (mesh == 0u || controller == 0u) {
        return 0u;
    }
    const uint32_t skeleton = read32(mesh + 148u);
    if (!plausible(skeleton)) {
        return 0u;
    }
    out_words[0] = read8(skeleton + 57u);
    out_words[1] = read8(skeleton + 58u);
    for (uint32_t i = 0; i < 5u; ++i) {
        out_words[2u + i] = read32(skeleton + 60u + 4u * i);
    }
    for (uint32_t i = 0; i < 6u; ++i) {
        out_words[7u + i] = read32(skeleton + 80u + 4u * i);
    }
    uint32_t written = 13u;
    uint32_t ops = 0u;
    uint32_t record_uid = 0u;
    uint32_t record_weight_bits = 0u;
    const auto emit = [&](uint32_t kind, uint32_t record) {
        const uint32_t bones = kind == 0u ? 5u : 6u;
        const uint32_t words = 5u + 4u * bones;
        if (!plausible(record) || written + words > word_capacity) {
            return;
        }
        out_words[written++] = record_uid;
        out_words[written++] = kind;
        out_words[written++] = read32(record);
        out_words[written++] = read32(record + 4u);
        out_words[written++] = record_weight_bits;
        for (uint32_t b = 0; b < bones; ++b) {
            for (uint32_t k = 0; k < 4u; ++k) {
                out_words[written++] = read32(record + 16u + 16u * b + 4u * k);
            }
        }
        ++ops;
    };
    // Every node of every playing record's tree, in the shape the leaf export walks.
    uint32_t stack[64];
    const auto walk_tree = [&](uint32_t root) {
        int depth = 0;
        if (plausible(root)) {
            stack[depth++] = root;
        }
        int steps = 0;
        while (depth > 0 && ++steps < 512) {
            const uint32_t node = stack[--depth];
            if (!plausible(node)) {
                continue;
            }
            if (out_words[0] != 0u) {
                emit(0u, read32(node + 8u));
            }
            if (out_words[1] != 0u) {
                emit(1u, read32(node + 12u));
            }
            const auto push = [&](uint32_t child) {
                if (depth < 64 && plausible(child)) {
                    stack[depth++] = child;
                }
            };
            const uint32_t node_type = read32(node + 20u);
            switch (node_type) {
                case 1u:
                case 6u: {
                    float t = readf(node + 32u);
                    if (!std::isfinite(t)) {
                        t = 0.0f;
                    }
                    t = std::clamp(t, 0.0f, 1.0f);
                    if (node_type == 6u) {
                        t = t * t * (3.0f - 2.0f * t);
                    }
                    if (t <= 0.0001f) {
                        push(read32(node + 24u));
                    } else if (t >= 0.9999f) {
                        push(read32(node + 28u));
                    } else {
                        push(read32(node + 24u));
                        push(read32(node + 28u));
                    }
                    break;
                }
                case 2u: {
                    const uint32_t begin = read32(node + 28u);
                    const uint32_t end = read32(node + 32u);
                    if (plausible(begin) && end >= begin && end - begin <= 4u * 64u) {
                        for (uint32_t at = begin; at + 4u <= end; at += 4u) {
                            const uint32_t child = read32(at);
                            if (plausible(child) && readf(child + 16u) > 1e-5f) {
                                push(child);
                            }
                        }
                    }
                    break;
                }
                case 3u:
                    push(read32(node + 28u));
                    push(read32(node + 24u));
                    break;
                case 4u:
                    push(read32(node + 24u));
                    break;
                case 5u:
                    push(read32(node + 28u));
                    break;
                default:
                    break;
            }
        }
    };
    // The record lists at comp19+96 (primaries) and +108 (overlays): std::list nodes, record
    // at node+8, tree root at record+36, weight at +20, uid at +32, state 2 = finished.
    const auto walk_list = [&](uint32_t list) {
        const uint32_t sentinel = read32(list + 4u);
        const uint32_t size = read32(list + 8u);
        if (!plausible(sentinel) || size == 0u || size > 64u) {
            return;
        }
        uint32_t node = read32(sentinel);
        for (uint32_t i = 0u; i < size && plausible(node) && node != sentinel; ++i) {
            const uint32_t record = read32(node + 8u);
            node = read32(node);
            if (!plausible(record) || read32(record + 28u) == 2u) {
                continue;
            }
            record_uid = read32(record + 32u);
            record_weight_bits = read32(record + 20u);
            walk_tree(read32(record + 36u));
        }
    };
    const uint32_t root = read32(controller + 156u);
    if (plausible(root)) {
        record_uid = 0u;
        record_weight_bits = 0x3F800000u;
        walk_tree(root);
    }
    walk_list(controller + 96u);
    walk_list(controller + 108u);
    return ops;
}

/// WHETHER THE GUEST POSES A RIG THIS TICK: 2, not stated. Fable 2's view gate is
/// `sub_822142E8(GA, GA+0x28)` (`bl` 0x8220D4A4 in `sub_8220D1B8`; disc `sub_82214420` from
/// `sub_8220D2F0`), GA = component 3: GA+0xCA -> yes (0x82214308) before anything else; else
/// GA+0x68 < GA+0x28² and, with byte_833194A9 and a proxy at GA+0x18, engine+0x70 - proxy+8
/// (engine = *(*(*(*(0x83496AB8)+0xC)+0x68)+4), vtable 0x82001CCC slot 4 `sub_8220C1A0`) > 30 ->
/// no, < 4 -> yes; then GA+0xCB. GA+0x68/+0xCB are refreshed only past the +0xCA return
/// (`sub_822141A8` 0x82214324). KeepAnimatedInView (above) writes GA+0xCA = 1 on every live
/// entity with the component, so the gate answers our own write and its view terms are frozen:
/// reading it back would state the bridge, not the guest. Fable 3 answers from its gate
/// (Fable3/src/hostbridge/src/pose_gate_feed.cpp).
/// Evaluated from GA+0xCA, distances, and render proxy age without calling Bridge state getters.
static uint32_t EvalEntityPoseGate(const uint8_t* base, uint32_t entity) {
    if (refii_bridge_keep_animated_in_view() != 0 || base == nullptr ||
        entity < 0x10000u || entity >= 0xC0000000u) {
        return 2u;
    }
    const uint32_t renderable = EntityComponent(base, entity, 3u);
    if (renderable == 0u) {
        return 2u;
    }
    if (GuestByteAt(base, renderable + 0xCAu) != 0u) {
        return 1u;
    }
    const auto read_f32 = [base](uint32_t at) {
        const uint32_t bits = GuestWordAt(base, at);
        float value = 0.0f;
        std::memcpy(&value, &bits, sizeof(value));
        return value;
    };
    const float max_dist = read_f32(renderable + 0x28u);
    const float dist_sq = read_f32(renderable + 0x68u);
    const bool within =
        std::isfinite(max_dist) && std::isfinite(dist_sq) && dist_sq < (max_dist * max_dist);
    if (GuestByteAt(base, refii::guest::Address(0x833194A9u)) != 0u) {
        const uint32_t proxy = GuestWordAt(base, renderable + 0x18u);
        const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
        if (plausible(proxy)) {
            const uint32_t root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
            const uint32_t game = plausible(root) ? GuestWordAt(base, root + 0xCu) : 0u;
            const uint32_t comp = plausible(game) ? GuestWordAt(base, game + 0x68u) : 0u;
            const uint32_t engine = plausible(comp) ? GuestWordAt(base, comp + 4u) : 0u;
            if (plausible(engine)) {
                const int32_t since = static_cast<int32_t>(
                    GuestWordAt(base, engine + 0x70u) - GuestWordAt(base, proxy + 8u));
                if (since > 30) {
                    return 0u;
                }
                if (since < 4 && within) {
                    return 1u;
                }
            }
        }
    }
    return GuestByteAt(base, renderable + 0xCBu) != 0u && within ? 1u : 0u;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityPoseGate(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    return EvalEntityPoseGate(base, entity);
}

/// THE BODY'S PROPORTIONS. After the fold the guest runs `sub_822BF9B8(pose, skel, tier, rec)`
/// with the entity's combined skeletal morph record — the smart pointer at comp6+152 — whose
/// entries (48 bytes: int bone @0, float4 offset @16, float4 scale @32; vector at rec+20..+24,
/// bone count at rec+12 which `sub_822BF9B8` requires to equal the skeleton's parent table;
/// sorted by bone, only bones that differ from identity) add a translation offset and a scale
/// per bone: `t += off / parent.scale` (bone 1 with rec+36 > 0 scales x/y and adds off.z), then
/// `s.xyz *= sc`. The record is rebuilt by the GraphicAppearanceMorph component's commit
/// (`sub_825B9060`) from the GDB SkeletalMorphs weighted by the live strengths — fat, thin,
/// strength, skill, will, morality, age — so it changes as the character does; it starts as
/// the model's bind record (comp6+160) and is never null for a skinned model. The guest's
/// model-space compose carries no scale (`sub_821F57D0` composes quat and translation only),
/// so a bone's scale is ITS OWN, not inherited; `sub_821E5AC0` pre-multiplies each child's
/// translation by its parent's scale instead. Words per entry: [0] bone index in the guest
/// skeleton, [1..3] offset xyz bits, [4..6] scale xyz bits. Returns the entry count.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetBoneMorph(uint32_t entity, uint32_t* out_words,
                                                     uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < REFII_BONE_MORPH_WORDS) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xE0000000u;
    };
    const auto read32 = [&](uint32_t address) { return GuestWordAt(base, address); };
    if (!plausible(entity)) {
        return 0u;
    }
    // Component 6 by the entity's own lookup: presence bit, then the accelerator, then the
    // vector — the same walk RefiiHostGetEntityAnimState makes for component 19.
    constexpr uint32_t kMeshId = 6u;
    if (((read32(entity + 0x24u) >> kMeshId) & 1u) == 0u) {
        return 0u;
    }
    const uint32_t mesh = EntityComponent(base, entity, kMeshId);
    if (!plausible(mesh)) {
        return 0u;
    }
    const uint32_t record = read32(mesh + 152u);
    if (!plausible(record)) {
        return 0u;
    }
    const uint32_t entries = read32(record + 20u);
    const uint32_t entries_end = read32(record + 24u);
    if (!plausible(entries) || entries_end < entries || (entries_end - entries) > 48u * 512u) {
        return 0u;
    }
    const uint32_t max_entries = word_capacity / REFII_BONE_MORPH_WORDS;
    const uint32_t available = (entries_end - entries) / 48u;
    const uint32_t count = std::min(available, max_entries);
    if (count == 0u) {
        return 0u;
    }
    static thread_local uint32_t raw_morph[512u * 12u];
    CopyGuest(base, entries, raw_morph, static_cast<size_t>(count) * 48u);
    for (uint32_t i = 0u; i < count; ++i) {
        const uint32_t* src = raw_morph + (i * 12u);
        uint32_t* out = out_words + (i * REFII_BONE_MORPH_WORDS);
        out[0] = __builtin_bswap32(src[0]);
        out[1] = __builtin_bswap32(src[4]);
        out[2] = __builtin_bswap32(src[5]);
        out[3] = __builtin_bswap32(src[6]);
        out[4] = __builtin_bswap32(src[8]);
        out[5] = __builtin_bswap32(src[9]);
        out[6] = __builtin_bswap32(src[10]);
    }
    return count;
}

/// Dirty-checked morph fingerprint combining hook-bumped morphGeneration, record/vector pointers,
/// height factor, and bulk guest morph bytes so stationary unchanged NPCs skip GetBoneMorph + GetBoneMorphHeight.
REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetEntityMorphState(uint32_t entity, uint32_t* out_height_bits) {
    if (out_height_bits != nullptr) {
        *out_height_bits = 0u;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory == nullptr ? nullptr : memory->virtual_membase();
    const uint32_t gen = refii_bridge_morph_generation(entity);
    if (base == nullptr || entity < 0x10000u || entity >= 0xE0000000u) {
        return gen == 0u ? 0ULL : refii::hostcore::Fnv1aMixU32(refii::hostcore::kRefiiFnv1aOffsetBasis, gen);
    }

    constexpr uint32_t kMeshId = 6u;
    if (((GuestWordAt(base, entity + 0x24u) >> kMeshId) & 1u) == 0u) {
        return gen == 0u ? 0ULL : refii::hostcore::Fnv1aMixU32(refii::hostcore::kRefiiFnv1aOffsetBasis, gen);
    }
    const uint32_t mesh = EntityComponent(base, entity, kMeshId);
    const uint32_t record = mesh >= 0x10000u && mesh < 0xE0000000u ? GuestWordAt(base, mesh + 152u) : 0u;
    if (record < 0x10000u || record >= 0xE0000000u) {
        return gen == 0u ? 0ULL : refii::hostcore::Fnv1aMixU32(refii::hostcore::kRefiiFnv1aOffsetBasis, gen);
    }

    const uint32_t entries = GuestWordAt(base, record + 20u);
    const uint32_t entries_end = GuestWordAt(base, record + 24u);
    const uint32_t height_bits = GuestWordAt(base, record + 36u);
    if (out_height_bits != nullptr) {
        *out_height_bits = height_bits;
    }

    auto& morph_cache = refii::hostcore::AnimBatchCache();
    uint64_t cached_hash = 0ULL;
    if (morph_cache.TryGetMorphHash(entity, gen, record, entries, entries_end, height_bits, &cached_hash)) {
        return cached_hash;
    }

    uint64_t hash = refii::hostcore::kRefiiFnv1aOffsetBasis;
    hash = refii::hostcore::Fnv1aMixU32(hash, gen);
    hash = refii::hostcore::Fnv1aMixU32(hash, record);
    hash = refii::hostcore::Fnv1aMixU32(hash, entries);
    hash = refii::hostcore::Fnv1aMixU32(hash, entries_end);
    hash = refii::hostcore::Fnv1aMixU32(hash, height_bits);
    if (entries >= 0x10000u && entries < 0xE0000000u && entries_end > entries && (entries_end - entries) <= 48u * 512u) {
        const uint32_t byte_len = entries_end - entries;
        static thread_local uint8_t scratch[512u * 48u];
        CopyGuest(base, entries, scratch, byte_len);
        hash = refii::hostcore::Fnv1aMixBytes(hash, scratch, byte_len);
    }
    const uint64_t result = hash == 0ULL ? 1ULL : hash;
    morph_cache.CommitMorphHash(entity, gen, record, entries, entries_end, height_bits, result);
    return result;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetAnimMask(uint32_t node, uint8_t* out_bytes, uint32_t capacity,
                                                    uint32_t* out_skeleton_id) {
    if (out_skeleton_id != nullptr) {
        *out_skeleton_id = 0u;
    }
    if (out_bytes == nullptr || capacity == 0u) {
        return 0u;
    }
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xE0000000u;
    };
    if (!plausible(node) || GuestWordAt(base, node + 20u) != 4u) {
        return 0u;
    }
    const uint32_t begin = GuestWordAt(base, node + 36u);
    const uint32_t end = GuestWordAt(base, node + 40u);
    if (!plausible(begin) || end < begin || end - begin > 1024u) {
        return 0u;
    }
    if (out_skeleton_id != nullptr) {
        *out_skeleton_id = GuestWordAt(base, node + 28u);
    }
    uint32_t written = 0u;
    for (uint32_t at = begin; at < end && written < capacity; ++at) {
        out_bytes[written++] = GuestByteAt(base, at);
    }
    return written;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityAnimState(uint32_t entity, uint32_t* out_words, uint32_t word_capacity,
                                                            uint32_t* out_flags) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    return EntityAnimStateWalk(base, entity, out_words, word_capacity, out_flags,
                               nullptr, 0u, nullptr, nullptr, nullptr);
}

/// Single-pass batched animation state + inline aim/look post-op walk for `count` entities.
/// Reuses the comp-19 flatten pass to extract aim/look post-ops (skipping post-op walking
/// entirely when skeleton+57 and skeleton+58 are both 0) and skips unchanged payloads via
/// `RefiiAnimBatchCache`.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetDirtyAnimStates(
    const uint32_t* entities,
    const uint32_t* request_flags,
    uint32_t count,
    refii::hostcore::RefiiAnimBatchHeader* out_headers,
    uint32_t* out_leaf_words,
    uint32_t leaf_word_capacity,
    uint32_t* out_post_op_words,
    uint32_t post_op_word_capacity) {
    if (entities == nullptr || out_headers == nullptr || count == 0u) {
        return 0u;
    }

    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    auto& cache = refii::hostcore::AnimBatchCache();

    static constexpr uint32_t kMaxEntityLeaves = 128u;
    static constexpr uint32_t kMaxEntityPostOpWords = 4096u;
    static thread_local uint32_t scratch_leaves[kMaxEntityLeaves * REFII_ANIM_LEAF_WORDS];
    static thread_local uint32_t scratch_post_ops[kMaxEntityPostOpWords];

    uint32_t leaf_used = 0u;
    uint32_t post_op_used = 0u;
    const auto batch_lock = cache.LockBatch();

    for (uint32_t i = 0u; i < count; ++i) {
        const uint32_t entity = entities[i];
        const uint32_t req = request_flags != nullptr ? request_flags[i] : 0u;
        const bool want_post_ops = (req & refii::hostcore::kRefiiAnimRequestWantPostOps) != 0u;
        const bool force_refresh = (req & refii::hostcore::kRefiiAnimRequestForceRefresh) != 0u;

        refii::hostcore::RefiiAnimBatchHeader& hdr = out_headers[i];
        hdr = refii::hostcore::RefiiAnimBatchHeader{};
        hdr.entity = entity;
        hdr.pose_gate = (refii_bridge_is_classic_renderer() != 0 && base != nullptr)
            ? static_cast<uint8_t>(EvalEntityPoseGate(base, entity))
            : 2u;

        if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
            hdr.status = refii::hostcore::kRefiiAnimStatusAnimUnchanged |
                         refii::hostcore::kRefiiAnimStatusPostOpsUnchanged;
            continue;
        }

        uint32_t anim_flags = 0u;
        uint16_t raw_post_op_count = 0u;
        uint8_t has_post_op_header = 0u;
        bool raw_post_op_truncated = false;
        const uint32_t raw_leaves = EntityAnimStateWalk(
            base, entity, scratch_leaves, kMaxEntityLeaves * REFII_ANIM_LEAF_WORDS, &anim_flags,
            want_post_ops ? scratch_post_ops : nullptr,
            want_post_ops ? kMaxEntityPostOpWords : 0u,
            &raw_post_op_count, &has_post_op_header, &raw_post_op_truncated);

        hdr.anim_flags = anim_flags;
        const uint16_t leaves = static_cast<uint16_t>(
            raw_leaves < kMaxEntityLeaves ? raw_leaves : kMaxEntityLeaves);
        const uint32_t leaf_words = static_cast<uint32_t>(leaves) * REFII_ANIM_LEAF_WORDS;
        const uint64_t anim_hash = refii::hostcore::Fnv1aMixWords(
            refii::hostcore::kRefiiFnv1aOffsetBasis, scratch_leaves, leaf_words);

        if (!force_refresh && cache.IsAnimUnchangedUnlocked(entity, anim_hash, anim_flags, leaves)) {
            hdr.status |= refii::hostcore::kRefiiAnimStatusAnimUnchanged;
        } else if (leaves > 0u) {
            if (out_leaf_words != nullptr && leaf_words <= leaf_word_capacity &&
                leaf_used <= leaf_word_capacity - leaf_words) {
                std::memcpy(out_leaf_words + leaf_used, scratch_leaves, leaf_words * sizeof(uint32_t));
                hdr.leaf_offset = leaf_used;
                hdr.leaf_count = leaves;
                leaf_used += leaf_words;
                cache.CommitAnimUnlocked(entity, anim_hash, anim_flags, leaves);
            } else {
                hdr.status |= refii::hostcore::kRefiiAnimStatusLeavesTruncated;
            }
        } else {
            hdr.leaf_count = 0u;
            cache.CommitAnimUnlocked(entity, anim_hash, anim_flags, 0u);
        }

        if (!want_post_ops) {
            hdr.status |= refii::hostcore::kRefiiAnimStatusPostOpsUnchanged;
            continue;
        }

        if (has_post_op_header != 0u) {
            hdr.status |= refii::hostcore::kRefiiAnimStatusHasPostOpHeader;
        }

        uint32_t post_words = has_post_op_header != 0u ? 13u : 0u;
        for (uint32_t op = 0u; op < raw_post_op_count && post_words + 2u <= kMaxEntityPostOpWords; ++op) {
            const uint32_t op_kind = scratch_post_ops[post_words + 1u];
            const uint32_t op_words = 5u + 4u * (op_kind == 0u ? 5u : 6u);
            if (post_words + op_words > kMaxEntityPostOpWords) {
                raw_post_op_truncated = true;
                break;
            }
            post_words += op_words;
        }

        const uint64_t post_hash = refii::hostcore::Fnv1aMixWords(
            refii::hostcore::kRefiiFnv1aOffsetBasis, scratch_post_ops, post_words);
        if (!force_refresh && !raw_post_op_truncated &&
            cache.IsPostOpsUnchangedUnlocked(entity, post_hash, raw_post_op_count, has_post_op_header != 0u)) {
            hdr.status |= refii::hostcore::kRefiiAnimStatusPostOpsUnchanged;
        } else if (raw_post_op_truncated) {
            hdr.status |= refii::hostcore::kRefiiAnimStatusPostOpsTruncated;
        } else if (post_words > 0u) {
            if (out_post_op_words != nullptr && post_words <= post_op_word_capacity &&
                post_op_used <= post_op_word_capacity - post_words) {
                std::memcpy(out_post_op_words + post_op_used, scratch_post_ops, post_words * sizeof(uint32_t));
                hdr.post_op_offset = post_op_used;
                hdr.post_op_count = raw_post_op_count;
                post_op_used += post_words;
                cache.CommitPostOpsUnlocked(entity, post_hash, raw_post_op_count, has_post_op_header != 0u);
            } else {
                hdr.status |= refii::hostcore::kRefiiAnimStatusPostOpsTruncated;
            }
        } else {
            cache.CommitPostOpsUnlocked(entity, post_hash, 0u, false);
        }
    }

    return count;
}

/// `out_torn` is set when the read could not be made coherent — see the snapshot comment in
/// `RefiiHostReadEntityRig`. The bones are still filled in on a torn read, because the
/// caller is better placed to decide between last frame's pose and this one.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityPose(uint32_t entity, float* out_transforms, int32_t* out_parents,
                                uint32_t max_bones, uint32_t* out_space, uint32_t* out_torn) {
    return RefiiHostReadEntityRig(entity, out_transforms, out_parents, max_bones, out_space,
                                  out_torn, false);
}

/// The REST pose of a character's rig — the bind pose Godot needs to build its skin.
///
/// Separate from the live pose because it is read ONCE per model and never changes, while
/// the live pose is read every frame. Same bone ordering and same parent table, so the two
/// index the same rig.
///
/// It is stored LOCAL and has to be composed through the parent chain to be useful, which is
/// the opposite of the live pose. Verified rather than assumed: `sub_82B73170` computes the
/// count as `(*(skel+148) - *(skel+144)) / 48`, copies those elements to a scratch buffer,
/// and runs the local-to-model converter `sub_82B734B0` ON THE COPY — you do not convert
/// something that is already converted.
///
/// Bones come back parent-before-child, so one forward pass composes them.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityRestPose(uint32_t entity, float* out_transforms,
                                    int32_t* out_parents, uint32_t max_bones) {
    return RefiiHostReadEntityRig(entity, out_transforms, out_parents, max_bones, nullptr,
                                  nullptr, true);
}

/// The guest's own NAME for each of a character's bones.
///
/// THIS IS WHAT MAKES A CHARACTER DRAWABLE. The `.mdl` numbers its bones one way and the
/// guest's runtime skeleton numbers them another — 143 against 161 for the child hero, and
/// 39 against 39 with only 11 of the parent links agreeing for a chicken. A mesh's
/// BLENDINDICES address the model's table, so binding them to a skeleton built in the
/// guest's order attaches every vertex to the wrong bone and the character renders as a fan
/// of spikes. The name is the only key both sides share.
///
/// WHERE THE CHARACTERS ARE. `sub_821B5508` is the guest's own find-bone-by-name and is the
/// ground truth for all of this:
///
///     v3 = *(skel + 44);                    // skel+0x2C, bone table begin
///     v4 = (*(skel + 48) - v3) >> 3;        // 8 bytes per entry
///     for ( i = (int *)(v3 + 4); ; i += 2 ) // &bone[0].name, stride 8
///         if ( *i == v5 ) ...               // *a2, compared WITHOUT a dereference
///
/// so the dword at `bone + 4` IS the string node, not a handle to be resolved. The node's
/// own layout comes from the comparator it falls back on when the pointers differ,
/// `LHString_CBasicString_char_operator` @ 0x8226D790, which is called with those same two
/// node pointers:
///
///     return *(_DWORD *)(a1 + 4) == *(_DWORD *)(a2 + 4)
///         && sub_8226D7F8(*(_BYTE **)a1, *(_BYTE **)a2) == 0;
///
/// — `node + 4` is the byte length and `*(char**)node` is NUL-terminated ASCII. Plain
/// characters, in memory, in the shipped build: a strcmp cannot work otherwise.
///
/// A null node is legitimate and means an unnamed bone, not a failure — the guest degrades
/// it to the shared empty string at 0x8208FFDF, which is a single 0x00 byte. Names are also
/// INTERNED through a global set, so two bones with the same name share one node; that is
/// why the scan above has a pointer fast path, and it is why a caller must never key a map
/// on the pointer.
///
/// Fills `max_bones * stride` bytes, one NUL-padded name per bone. Returns the bone count,
/// or 0 when the entity carries no animated mesh.
///
/// The STRIDE is the caller's, not a constant here, so there is exactly one owner of it. A
/// matching pair of constants either side of a P/Invoke is a thing that drifts, and it
/// drifts silently: the reader simply starts finding the tail of the previous name.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityBoneNames(uint32_t entity, char* out_names, uint32_t stride,
                                     uint32_t max_bones) {
    constexpr uint8_t kAnimatedMeshId = 6u;

    if (out_names == nullptr || max_bones == 0u || stride < 2u) {
        return 0u;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0u;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) -> uint8_t { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    if (!plausible(entity) || ((read32(entity + 0x24u) >> kAnimatedMeshId) & 1u) == 0u) {
        return 0u;
    }

    const uint32_t component = EntityComponent(base, entity, kAnimatedMeshId);

    if (!plausible(component)) {
        return 0u;
    }

    const uint32_t skeleton = read32(component + 0x94u);
    if (!plausible(skeleton)) {
        return 0u;
    }

    const uint32_t table = read32(skeleton + 0x2Cu);
    const uint32_t table_end = read32(skeleton + 0x30u);
    if (!plausible(table) || table_end <= table) {
        return 0u;
    }

    uint32_t bones = (table_end - table) / 8u;
    if (bones > max_bones) {
        bones = max_bones;
    }
    if (bones == 0u) {
        return 0u;
    }
    std::memset(out_names, 0, (size_t)bones * stride);

    static thread_local uint32_t bone_table_words[256u * 2u];
    CopyGuest(base, table, bone_table_words, static_cast<size_t>(bones) * 8u);

    for (uint32_t i = 0u; i < bones; ++i) {
        char* slot = out_names + ((size_t)i * stride);
        const uint32_t node = __builtin_bswap32(bone_table_words[(i * 2u) + 1u]);
        if (!plausible(node)) {
            continue;  // unnamed — the guest's own empty-string case, not an error
        }

        uint32_t node_words[2]{};
        CopyGuest(base, node, node_words, sizeof(node_words));
        const uint32_t chars = __builtin_bswap32(node_words[0]);
        uint32_t length = __builtin_bswap32(node_words[1]);
        if (!plausible(chars) || length == 0u) {
            continue;
        }

        // The length is the guest's, so it is clamped rather than trusted: a torn read of a
        // string being rebuilt would otherwise walk off into whatever follows it.
        if (length > stride - 1u) {
            length = stride - 1u;
        }

        CopyGuest(base, chars, slot, length);
        slot[length] = '\0';
    }

    return bones;
}

/// Each guest skeleton bone's PARENT index, -1 for a root, in the order of
/// RefiiHostGetEntityBoneNames. The skeleton's bone table (comp6+0x94 -> +0x2C..+0x30) holds
/// 8-byte entries {parent index, name}; `sub_82B7F348` builds the tree the model is matched
/// against from that first word (`*(_DWORD *)v11 == -1` is the root).
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityBoneParents(uint32_t entity, int32_t* out_parents,
                                                             uint32_t max_bones) {
    constexpr uint8_t kAnimatedMeshId = 6u;
    if (out_parents == nullptr || max_bones == 0u) {
        return 0u;
    }

    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) -> uint32_t { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    if (!plausible(entity) || ((read32(entity + 0x24u) >> kAnimatedMeshId) & 1u) == 0u) {
        return 0u;
    }

    const uint32_t component = EntityComponent(base, entity, kAnimatedMeshId);
    if (!plausible(component)) {
        return 0u;
    }

    const uint32_t skeleton = read32(component + 0x94u);
    if (!plausible(skeleton)) {
        return 0u;
    }

    const uint32_t table = read32(skeleton + 0x2Cu);
    const uint32_t table_end = read32(skeleton + 0x30u);
    if (!plausible(table) || table_end <= table) {
        return 0u;
    }

    uint32_t bones = (table_end - table) / 8u;
    if (bones > max_bones) {
        bones = max_bones;
    }
    if (bones > 512u) {
        bones = 512u;
    }

    static thread_local uint32_t parent_words[512u * 2u];
    CopyGuest(base, table, parent_words, static_cast<size_t>(bones) * 8u);
    for (uint32_t i = 0u; i < bones; ++i) {
        const int32_t parent = static_cast<int32_t>(__builtin_bswap32(parent_words[i * 2u]));
        out_parents[i] = parent >= 0 && static_cast<uint32_t>(parent) < bones ? parent : -1;
    }

    return bones;
}

/// Batched sparse non-unit bone scales (+0x20 lane) and distance-gated facial local quaternions
/// for Fable 2 clip-driven rigs, replacing RefiiHostGetEntityPose in Engine_ClipAnimator.TakeStatedPose.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPoseDeltas(
    const refii::hostcore::RefiiPoseDeltaRequest* requests,
    uint32_t request_count,
    refii::hostcore::RefiiPoseDeltaHeader* out_headers,
    refii::hostcore::RefiiSparseScale* out_scales,
    uint32_t scale_capacity,
    refii::hostcore::RefiiFacialQuat* out_facial_quats,
    uint32_t facial_capacity) {
    if (requests == nullptr || out_headers == nullptr || request_count == 0u) {
        return 0u;
    }

    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    auto& cache = refii::hostcore::AnimBatchCache();

    constexpr uint32_t kMaxDeltaBones = 256u;
    constexpr uint32_t kMaxFacialBones = 64u;
    static thread_local uint32_t first[kMaxDeltaBones * 12u];
    static thread_local uint32_t second[kMaxDeltaBones * 12u];
    static thread_local refii::hostcore::RefiiSparseScale scratch_scales[kMaxDeltaBones];
    static thread_local refii::hostcore::RefiiFacialBonePair facial_pairs[kMaxFacialBones];
    static thread_local refii::hostcore::RefiiFacialQuat scratch_facial[kMaxFacialBones];

    const auto load_be_f32 = [](uint32_t raw_word) -> float {
        const uint32_t swapped = __builtin_bswap32(raw_word);
        float out = 0.0f;
        std::memcpy(&out, &swapped, sizeof(out));
        return out;
    };

    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    uint32_t scale_used = 0u;
    uint32_t facial_used = 0u;
    const auto batch_lock = cache.LockBatch();

    for (uint32_t i = 0u; i < request_count; ++i) {
        const uint32_t entity = requests[i].entity;
        const uint32_t req_flags = requests[i].request_flags;
        const bool want_scales = (req_flags & refii::hostcore::kRefiiPoseRequestSparseScales) != 0u;
        const bool want_facial = (req_flags & refii::hostcore::kRefiiPoseRequestFacialQuats) != 0u;
        const bool force_refresh = (req_flags & refii::hostcore::kRefiiPoseRequestForceRefresh) != 0u;

        refii::hostcore::RefiiPoseDeltaHeader& hdr = out_headers[i];
        hdr = refii::hostcore::RefiiPoseDeltaHeader{};
        hdr.entity = entity;

        if (base == nullptr || !plausible(entity) || ((GuestWordAt(base, entity + 0x24u) >> 6u) & 1u) == 0u) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }
        const uint32_t component = EntityComponent(base, entity, 6u);
        const uint32_t skeleton = plausible(component) ? GuestWordAt(base, component + 0x94u) : 0u;
        if (!plausible(skeleton)) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }
        const uint32_t table_begin = GuestWordAt(base, skeleton + 0x2Cu);
        const uint32_t table_finish = GuestWordAt(base, skeleton + 0x30u);
        if (!plausible(table_begin) || table_finish <= table_begin) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }
        const uint32_t bones = (table_finish - table_begin) / 8u;
        if (bones == 0u || bones > kMaxDeltaBones) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }

        uint32_t pose = 0u;
        uint32_t published = 0u;
        uint32_t holder = GuestWordAt(base, component + 0x24u);
        bool from_block = false;
        const bool physics = EntityPhysicsOwnsPose(base, entity);
        if (!physics && plausible(holder)) {
            published = GuestWordAt(base, holder);
            if (plausible(published) && GuestWordAt(base, published + 8u) == GuestWordAt(base, skeleton + 0x14u)) {
                const uint32_t buffer = GuestWordAt(base, published + 0x10u);
                if (plausible(buffer)) {
                    pose = buffer;
                    from_block = true;
                }
            }
        }
        if (!from_block) {
            const uint32_t pose_end = GuestWordAt(base, component + 0x34u);
            pose = GuestWordAt(base, component + 0x30u);
            if (!plausible(pose) || pose_end < pose + (bones * 48u)) {
                hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
                continue;
            }
            published = pose;
        }

        if (!want_scales && !want_facial) {
            if (!force_refresh && cache.IsPoseDeltaUnchangedUnlocked(
                    entity, published, refii::hostcore::kRefiiFnv1aOffsetBasis, req_flags)) {
                hdr.status = refii::hostcore::kRefiiPoseDeltaStatusUnchanged;
            } else {
                cache.CommitPoseDeltaUnlocked(entity, published, refii::hostcore::kRefiiFnv1aOffsetBasis, req_flags);
            }
            continue;
        }

        // Zero-copy short-circuit: when guest folding is skipped (or idle), the published pose
        // block pointer stays unchanged — reject before copying/byte-swapping bones * 48 bytes.
        if (!force_refresh && from_block && published != 0u &&
            cache.MatchesPoseDeltaBlockUnlocked(entity, published, req_flags)) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusUnchanged;
            continue;
        }

        const size_t span = static_cast<size_t>(bones) * 48u;
        const uint32_t latch_before = physics ? GuestWordAt(base, component + 0x10u) : 0u;
        bool coherent = false;
        if (from_block) {
            for (int attempt = 0; attempt < 4 && !coherent; ++attempt) {
                CopyGuest(base, pose, first, span);
                coherent = GuestWordAt(base, holder) == published;
                if (!coherent) {
                    published = GuestWordAt(base, holder);
                    if (!plausible(published) ||
                        GuestWordAt(base, published + 8u) != GuestWordAt(base, skeleton + 0x14u)) {
                        pose = 0u;
                        break;
                    }
                    pose = GuestWordAt(base, published + 0x10u);
                    if (!plausible(pose)) {
                        pose = 0u;
                        break;
                    }
                }
            }
        } else {
            for (int attempt = 0; attempt < 4 && !coherent; ++attempt) {
                CopyGuest(base, pose, first, span);
                CopyGuest(base, pose, second, span);
                coherent = std::memcmp(first, second, span) == 0;
            }
        }
        if (pose == 0u) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }
        if (physics && (latch_before != 2u || GuestWordAt(base, component + 0x10u) != 2u)) {
            coherent = false;
        }

        // Big-endian IEEE-754 1.0f (`0x3F800000u`) as stored in little-endian guest memory copy.
        constexpr uint32_t kUnitFloatBeRaw = 0x0000803Fu;
        uint64_t hash = refii::hostcore::kRefiiFnv1aOffsetBasis;
        uint32_t sparse_total = 0u;
        if (want_scales) {
            for (uint32_t b = 0u; b < bones; ++b) {
                const uint32_t* raw_bone = first + (b * 12u);
                const uint32_t r0 = raw_bone[8];
                const uint32_t r1 = raw_bone[9];
                const uint32_t r2 = raw_bone[10];
                if (r0 == kUnitFloatBeRaw && r1 == kUnitFloatBeRaw && r2 == kUnitFloatBeRaw) {
                    continue;
                }
                const float scale_floats[3] = {load_be_f32(r0), load_be_f32(r1), load_be_f32(r2)};
                if (std::fabs(scale_floats[0] - 1.0f) > 1e-5f ||
                    std::fabs(scale_floats[1] - 1.0f) > 1e-5f ||
                    std::fabs(scale_floats[2] - 1.0f) > 1e-5f) {
                    scratch_scales[sparse_total++] = refii::hostcore::RefiiSparseScale{
                        static_cast<uint16_t>(b), 0u, scale_floats[0], scale_floats[1], scale_floats[2]};
                    hash = refii::hostcore::Fnv1aMixU32(hash, b);
                    hash = refii::hostcore::Fnv1aMixBytes(hash, scale_floats, 12u);
                }
            }
        }

        uint32_t facial_total = 0u;
        if (want_facial && coherent && GuestWordAt(base, component + 0x14u) == 2u) {
            const uint64_t skel_key = (static_cast<uint64_t>(skeleton) << 32) | bones;
            const uint32_t pair_count = cache.GetFacialBonesUnlocked(skel_key, facial_pairs, kMaxFacialBones);
            for (uint32_t f = 0u; f < pair_count; ++f) {
                const uint16_t gb = facial_pairs[f].guest_bone;
                const int16_t gp = facial_pairs[f].parent_guest_bone;
                if (gb == 0u || gb >= bones || gp < 0 || static_cast<uint32_t>(gp) >= bones) {
                    continue;
                }
                const uint32_t* raw_ob = first + (gb * 12u);
                const uint32_t* raw_pb = first + (gp * 12u);
                const float ox = load_be_f32(raw_ob[0]), oy = load_be_f32(raw_ob[1]),
                            oz = load_be_f32(raw_ob[2]), ow = load_be_f32(raw_ob[3]);
                const float px = load_be_f32(raw_pb[0]), py = load_be_f32(raw_pb[1]),
                            pz = load_be_f32(raw_pb[2]), pw = load_be_f32(raw_pb[3]);
                if (!std::isfinite(ox) || !std::isfinite(oy) || !std::isfinite(oz) || !std::isfinite(ow) ||
                    !std::isfinite(px) || !std::isfinite(py) || !std::isfinite(pz) || !std::isfinite(pw)) {
                    continue;
                }
                const float olenSq = ox * ox + oy * oy + oz * oz + ow * ow;
                const float plenSq = px * px + py * py + pz * pz + pw * pw;
                if (olenSq < 1e-8f || plenSq < 1e-8f) {
                    continue;
                }
                const float oinv = 1.0f / std::sqrt(olenSq);
                const float pinv = 1.0f / std::sqrt(plenSq);
                const float bx = ox * oinv, by = oy * oinv, bz = oz * oinv, bw = ow * oinv;
                const float ax = -px * pinv, ay = -py * pinv, az = -pz * pinv, aw = pw * pinv;
                float lx = aw * bx + ax * bw + ay * bz - az * by;
                float ly = aw * by - ax * bz + ay * bw + az * bx;
                float lz = aw * bz + ax * by - ay * bx + az * bw;
                float lw = aw * bw - ax * bx - ay * by - az * bz;
                const float llenSq = lx * lx + ly * ly + lz * lz + lw * lw;
                if (llenSq > 1e-8f) {
                    const float linv = 1.0f / std::sqrt(llenSq);
                    lx *= linv;
                    ly *= linv;
                    lz *= linv;
                    lw *= linv;
                }
                scratch_facial[facial_total++] = refii::hostcore::RefiiFacialQuat{gb, 0u, lx, ly, lz, lw};
                hash = refii::hostcore::Fnv1aMixU32(hash, gb);
                hash = refii::hostcore::Fnv1aMixBytes(hash, &lx, 16u);
            }
        }

        if (!force_refresh && coherent && cache.IsPoseDeltaUnchangedUnlocked(entity, published, hash, req_flags)) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusUnchanged;
            continue;
        }

        bool truncated = false;
        if (sparse_total > 0u) {
            if (out_scales != nullptr && sparse_total <= scale_capacity &&
                scale_used <= scale_capacity - sparse_total) {
                std::memcpy(out_scales + scale_used, scratch_scales,
                            sparse_total * sizeof(refii::hostcore::RefiiSparseScale));
                hdr.scale_offset = scale_used;
                hdr.scale_count = static_cast<uint16_t>(sparse_total);
                scale_used += sparse_total;
            } else {
                hdr.status |= refii::hostcore::kRefiiPoseDeltaStatusScalesTruncated;
                truncated = true;
            }
        }
        if (facial_total > 0u) {
            if (out_facial_quats != nullptr && facial_total <= facial_capacity &&
                facial_used <= facial_capacity - facial_total) {
                std::memcpy(out_facial_quats + facial_used, scratch_facial,
                            facial_total * sizeof(refii::hostcore::RefiiFacialQuat));
                hdr.facial_offset = facial_used;
                hdr.facial_count = static_cast<uint16_t>(facial_total);
                facial_used += facial_total;
            } else {
                hdr.status |= refii::hostcore::kRefiiPoseDeltaStatusFacialTruncated;
                truncated = true;
            }
        }
        if (coherent && !truncated) {
            cache.CommitPoseDeltaUnlocked(entity, published, hash, req_flags);
        }
    }

    return request_count;
}

}  // extern "C"

namespace refii::fable2::bridge {

uint64_t Fable2SkeletonKey(const uint8_t* base, uint32_t entity) {
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 0u;
    }
    constexpr uint8_t kAnimatedMeshId = 6u;
    if (((GuestWordAt(base, entity + 0x24u) >> kAnimatedMeshId) & 1u) == 0u) {
        return 0u;
    }
    const uint32_t component = EntityComponent(base, entity, kAnimatedMeshId);
    if (component < 0x10000u || component >= 0xC0000000u) {
        return 0u;
    }
    const uint32_t skeleton = GuestWordAt(base, component + 0x94u);
    if (skeleton < 0x10000u || skeleton >= 0xC0000000u) {
        return 0u;
    }
    const uint32_t table = GuestWordAt(base, skeleton + 0x2Cu);
    const uint32_t table_end = GuestWordAt(base, skeleton + 0x30u);
    if (table < 0x10000u || table >= 0xC0000000u || table_end <= table) {
        return 0u;
    }
    const uint32_t bones = (table_end - table) / 8u;
    if (bones == 0u || bones > 512u) {
        return 0u;
    }
    return (static_cast<uint64_t>(skeleton) << 32) | bones;
}

}  // namespace refii::fable2::bridge
