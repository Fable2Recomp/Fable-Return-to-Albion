// refii - Fable 2 host bridge FX mesh, displacement, and camera feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {

/// Live-effect transforms refused this run: a torn read, or a node whose transform the guest
/// has never composed.
static std::atomic<uint32_t> g_fx_refused_transforms{0u};

/// EVERY PARTICLE EFFECT THE GUEST IS CURRENTLY PLAYING, so Godot can draw the ones it did not
/// place itself.
///
/// The level's ambient effects — torches, braziers, waterfalls — Godot resolves for itself out
/// of the GDB and spawns natively. Everything the guest starts at RUNTIME had no route to the
/// screen at all: spell casts, combat impacts, a fire catching. This is that route.
///
/// IT IS A MIRROR, NOT A HOOK, and that is only possible because the particle update sits on the
/// SIM path. The chain is `sub_82319BE8` (the wall-clock main loop) -> `sub_821DC270` ->
/// `sub_821DFDD0` (world update) -> `sub_83234C38` (CParticleSystemManager::Update) -> per
/// instance `sub_8322D988`. Nothing in it touches a present, a GPU wait or the render thread, so
/// the guest keeps ticking its particle systems perfectly well with our no-GPU latch set and
/// never drawing a pixel.
///
/// THE LIST is the flat vector every instance factory pushes into — `sub_8322A388`,
/// `sub_83230F00` and their siblings all end in `sub_82450DB8(&dword_8349E48C, ...)`. Its
/// removal side, `sub_83234338`, reads back `(dword_8349E494 - dword_8349E490) >> 3`, which
/// fixes the stride at 8: an instance pointer and its refcount node.
///
/// INDICES ARE NOT STABLE. That same function retires by swapping with the last element and
/// popping, so an effect's slot changes when an unrelated one ends. The instance POINTER is the
/// identity, which is why it is the first word out.
///
/// WHY THE TRANSFORM IS A WALK. `instance+0x50` looks like a world position and is not: it is
static uint32_t ReadParticleEntityTypeId(const uint8_t* base, uint32_t type) {
    if (type < 0x1000u || (uint64_t)type + 0x200ull > 0x100000000ull) {
        return 0xFFFFFFFFu;
    }
    const uint32_t type_vt = GuestWordAt(base, type);
    if (type_vt < 0x1000u || (uint64_t)type_vt + 0x40ull > 0x100000000ull) {
        return 0xFFFFFFFFu;
    }
    const uint32_t fn = GuestWordAt(base, type_vt + 20u);
    if (fn < 0x1000u || (uint64_t)fn + 8ull > 0x100000000ull) {
        return 0xFFFFFFFFu;
    }
    const uint32_t w0 = GuestWordAt(base, fn);
    const uint32_t w1 = GuestWordAt(base, fn + 4u);
    if ((w0 & 0xFFFF0000u) == 0x38600000u && w1 == 0x4E800020u) {
        return w0 & 0xFFFFu;
    }
    return 0xFFFFFFFFu;
}

/// THE PARTICLE-SYSTEM INSTANCE BEHIND EACH QUAD AND TRAIL TWIN, so the host can tell which
/// effects the guest is drawing itself. The twin keeps no pointer back to the sim, so the link is
/// walked from the sim side: every live instance (the vector at dword_8349E48C, {instance,
/// refnode} stride 8) whose class carries the render component at +0x150 (`sub_8322F600`
/// 0x8322F6C8 `addi r3,r31,0x150` -> `sub_83228588`) holds the renderer holder at component +28
/// (`*(a1+28) = v39`), i.e. instance +0x16C; the holder (vtable off_82001AC0) keeps the quad/trail
/// proxy at +24 and the proxy its twin handle at +4, -1 when none (`sub_82456E60`); the handle
/// indexes the twin table dword_8349F7AC and the twin repeats it at +16 (`sub_821E1F40`
/// `v24[4] = v21`). A class without the component reads past its end here, so a link counts
/// only when the holder's vtable and the table's twin both agree. Child components (the 496-byte
/// class's map at +460) are not walked: their twins have no owner.
static void ParticleTwinOwners(uint8_t* base, std::unordered_map<uint32_t, uint32_t>& owners) {
    owners.clear();
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const uint32_t begin = read32(refii::guest::Address(0x8349E490u));
    const uint32_t end = read32(refii::guest::Address(0x8349E494u));
    const uint32_t table = read32(refii::guest::Address(0x8349F7ACu));
    const uint32_t table_end = read32(refii::guest::Address(0x8349F7B0u));
    const uint32_t holder_vtable = refii::guest::Address(0x82001AC0u);
    if (!plausible(begin) || end < begin || end - begin > 8u * 8192u || !plausible(table) || table_end < table) {
        return;
    }
    const uint32_t handles = (table_end - table) / 4u;
    for (uint32_t at = begin; at + 8u <= end; at += 8u) {
        const uint32_t instance = read32(at);
        if (!plausible(instance)) {
            continue;
        }
        const uint32_t holder = read32(instance + 0x16Cu);
        if (!plausible(holder) || read32(holder) != holder_vtable) {
            continue;
        }
        const uint32_t proxy = read32(holder + 24u);
        if (!plausible(proxy)) {
            continue;
        }
        const uint32_t handle = read32(proxy + 4u);
        if (handle >= handles) {
            continue;
        }
        const uint32_t twin = read32(table + handle * 4u);
        if (plausible(twin) && read32(twin + 16u) == handle) {
            owners[twin] = instance;
        }
    }
}

}  // namespace

namespace refii::fable2::bridge {

const std::unordered_map<uint32_t, uint32_t>& CachedParticleTwinOwners(uint8_t* base) {
    static thread_local std::unordered_map<uint32_t, uint32_t> owners;
    static thread_local uint32_t cached_frame = 0xFFFFFFFFu;
    const uint32_t frame = refii_bridge_guest_frame();
    if (frame == cached_frame && !owners.empty()) {
        return owners;
    }
    ParticleTwinOwners(base, owners);
    cached_frame = frame;
    return owners;
}

}  // namespace refii::fable2::bridge

extern "C" {

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetActiveFx(uint32_t* out, uint32_t max_effects) {
    if (out == nullptr || max_effects == 0u) {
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

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const auto readf = [&read32](uint32_t at) {
        const uint32_t bits = read32(at);
        float value;
        std::memcpy(&value, &bits, sizeof(value));
        return value;
    };

    const auto read8 = [base](uint32_t at) { return GuestByteAt(base, at); };

    /// A guest pointer we are willing to dereference. The walk runs while the guest is mutating
    /// the vector, so a torn read is expected and must be refused rather than followed.
    ///
    /// THE WHOLE 32-BIT SPACE IS VALID, and narrowing it is how this returned nothing at all on
    /// its first run. The bound used to be `>= 0x82000000 && < 0x90000000`, which is roughly the
    /// EXECUTABLE IMAGE's range — fine for a global, useless for a pointer to a heap object.
    /// Every particle instance is allocated at runtime and lands outside it, so every entry was
    /// rejected and the feed reported an empty world.
    ///
    /// This is the same test the rest of this file uses for a guest buffer: non-null, and inside
    /// the guest's own 4 GB space with room for what we are about to read.
    const auto plausible = [](uint32_t ptr) {
        return ptr >= 0x1000u && (uint64_t)ptr + 0x200ull <= 0x100000000ull;
    };

    // The composed world matrix is read from `node + 0x20`; see the read site below.

    const uint32_t kVectorBegin = refii::guest::Address(0x8349E490u);
    const uint32_t kVectorEnd = refii::guest::Address(0x8349E494u);

    const uint32_t kReservedRootName = refii::guest::Address(0x8349E678u);

    /// 22 words per node: instance pointer, name hash, flags, live-particle count, the world
    /// position (3 floats), the world basis rows 0..2 (9 floats), the effect handle, the
    /// effect's intensity (float), the element's scale (float, +412), its fade-out fraction
    /// (float), the entity that owns the effect and the entity it is attached to (0 when
    /// none), and a stated colour's red, green, blue and alpha (floats; white here, where the
    /// effect's colour is the intensity above), and the particle flushes stated (0 here). Must
    /// match `HostBridge.ActiveFxStride`; no compiler checks it.
    constexpr uint32_t kStride = 27u;

    // Both ends re-read together: the vector reallocates as it grows and no lock is taken.
    const uint32_t begin = read32(kVectorBegin);
    const uint32_t end = read32(kVectorEnd);
    if (!plausible(begin) || end < begin) {
        return 0u;
    }

    const uint32_t span = end - begin;
    if ((span % 8u) != 0u || span > 0x40000u) {
        return 0u;
    }

    const uint32_t reserved_root = read32(kReservedRootName);

    // The guest's own per-effect "still working" count.
    //
    // The retire pass `sub_83234338` walks this registry (stride 28, `v8 = (end - begin) / 28`),
    // asks each node its virtual has-work question (`sub_832299C8`), and on a yes decrements
    // record+24 (`v15 = v10[6] - 1; v10[6] = v15;`). At zero the record is erased and the
    // effect's owner is told, so `record+24 > 0` is the guest's stated liveness. The has-work
    // body is virtual and differs per particle class, so it is not transcribed here.
    struct EffectWorkSlot {
        uint32_t instance;
        uint32_t working;
    };
    constexpr uint32_t kMaxEffectRegistry = 2048u;
    constexpr uint32_t kRegistryHashCap = 4096u;
    constexpr uint32_t kRegistryHashMask = kRegistryHashCap - 1u;
    EffectWorkSlot registry_table[kRegistryHashCap] = {};
    uint32_t registry_count = 0u;
    {
        const uint32_t rbegin = read32(refii::guest::Address(0x8349E480u));
        const uint32_t rend = read32(refii::guest::Address(0x8349E484u));
        if (plausible(rbegin) && rend > rbegin && ((rend - rbegin) % 28u) == 0u &&
            (rend - rbegin) <= 28u * kMaxEffectRegistry) {
            const uint32_t reg_total = (rend - rbegin) / 28u;
            constexpr uint32_t kRegChunk = 64u;
            uint32_t reg_buf[kRegChunk * 7u];
            for (uint32_t base_r = 0u; base_r < reg_total; base_r += kRegChunk) {
                const uint32_t batch = std::min(kRegChunk, reg_total - base_r);
                CopyGuest(base, rbegin + base_r * 28u, reg_buf, static_cast<std::size_t>(batch) * 28u);
                for (uint32_t j = 0u; j < batch; ++j) {
                    const uint32_t* entry = reg_buf + (j * 7u);
                    const uint32_t instance = __builtin_bswap32(entry[0]);
                    if (!plausible(instance)) {
                        continue;
                    }

                    const uint32_t working = __builtin_bswap32(entry[6]);
                    uint32_t slot = (instance * 2654435761u) & kRegistryHashMask;
                    for (uint32_t p = 0u; p < kRegistryHashCap; ++p) {
                        if (registry_table[slot].instance == 0u || registry_table[slot].instance == instance) {
                            registry_table[slot].instance = instance;
                            registry_table[slot].working = working;
                            break;
                        }
                        slot = (slot + 1u) & kRegistryHashMask;
                    }
                    ++registry_count;
                }
            }
        }
    }

    const uint32_t twin_table = read32(refii::guest::Address(0x8349F7ACu));
    const uint32_t twin_table_end = read32(refii::guest::Address(0x8349F7B0u));
    const uint32_t twin_handles =
        plausible(twin_table) && twin_table_end >= twin_table
            ? (twin_table_end - twin_table) / 4u
            : 0u;
    const uint32_t holder_vtable = refii::guest::Address(0x82001AC0u);
    const uint32_t count = span / 8u;
    uint32_t written = 0u;

    auto swap_u32 = [](uint32_t be_word) -> uint32_t { return __builtin_bswap32(be_word); };
    auto swap_f32 = [](uint32_t be_word) -> float {
        const uint32_t le = __builtin_bswap32(be_word);
        float f = 0.0f;
        std::memcpy(&f, &le, sizeof(f));
        return f;
    };

    constexpr uint32_t kVecChunk = 128u;
    uint32_t vec_buf[kVecChunk * 2u];
    uint32_t vec_loaded = count;

    for (uint32_t i = 0; i < count && written < max_effects; ++i) {
        if (i >= vec_loaded || (i % kVecChunk) == 0u) {
            const uint32_t batch = std::min(kVecChunk, count - i);
            CopyGuest(base, begin + i * 8u, vec_buf, static_cast<std::size_t>(batch) * 8u);
            vec_loaded = i + batch;
        }
        const uint32_t node = swap_u32(vec_buf[(i % kVecChunk) * 2u]);
        if (!plausible(node)) {
            continue;
        }

        // Skip killed/retired effect nodes before copying the 272-byte header.
        if (read8(node + 0xC8u) != 0u) {
            continue;
        }

        // Single 272-byte read covers vtable (+0x00), world[16] (+0x20..0x5F), +0xB0, +0xC4..0x10B.
        uint32_t hdr[68] = {};
        if (!CopyGuest(base, node, hdr, sizeof(hdr))) {
            continue;
        }
        const uint8_t* hdr_bytes = reinterpret_cast<const uint8_t*>(hdr);

        if (hdr_bytes[0xC8u] != 0u) {
            continue;
        }

        const uint32_t type = swap_u32(hdr[0xD0u >> 2]);
        if (!plausible(type)) {
            continue;
        }

        // `type+4` is FNV-1 of the node's LOWERCASED name — `sub_8323BE18` lower-cases twice and
        // calls `rex_lhResourceName_ComputeHash`, and `sub_822CA588` is FNV-1 (multiply THEN
        // xor), the same hash the particle bank is keyed on.
        const uint32_t name_hash = read32(type + 4u);
        if (name_hash == 0u) {
            continue;
        }

        // The synthetic root is exported, flagged (flags & 8). `sub_83233300` gives every
        // type-vector one root carrying the reserved name, and its matrix is the effect's
        // placement: the positioners write it (`sub_832325A8` → elem+80, `sub_83231C40` →
        // elem+16/+32) and every emitter hangs below it. A child's world matrix includes its own
        // motion (a spline node moves along its spline each tick), so it is not the placement.
        const bool is_root = name_hash == reserved_root;
        const uint32_t type_id = is_root ? 6u : ReadParticleEntityTypeId(base, type);

        // Still emitting: `+0xC4` counts down with -1 meaning forever, gated by the finite flag
        // at `+0x104` and the age/limit pair. Tells "spawning" from "running its last particles
        // out".
        const uint32_t remaining = swap_u32(hdr[0xC4u >> 2]);
        const uint8_t finite = hdr_bytes[0x104u];
        const float age = swap_f32(hdr[0xFCu >> 2]);
        const float limit = swap_f32(hdr[0x108u >> 2]);
        const bool emitting = remaining != 0u && (finite == 0u || age <= limit);

        // Single 88-byte read covers +0x14C..+0x1A3 (`live_particles` +0x154, `sim_d` +0x168,
        // `holder` +0x16C, `sys_def` +0x170, `elem_alpha` +408/+0x198, `scale` +412/+0x19C).
        uint32_t ext[22] = {};
        CopyGuest(base, node + 0x14Cu, ext, sizeof(ext));

        // Alive comes from the effect's stated working count in `0x8349E480`. When `sub_83234338`
        // stops or finishes an effect, it erases the record from `0x8349E480` and sets
        // `*(node_handle + 0x2C)` to `0xFFFFFFFF`, while the owning game component may keep the
        // instance and its `0x8349E490` nodes pooled with stale `remaining` / `live_particles`
        // fields. Any effect absent from the live registry is retired.
        const uint32_t node_handle = swap_u32(hdr[0xE8u >> 2]);
        const uint32_t live_particles = swap_u32(ext[(0x154u - 0x14Cu) >> 2]);
        bool alive = emitting || live_particles != 0u;
        if (plausible(node_handle)) {
            if (read32(node_handle + 0x2Cu) == 0xFFFFFFFFu) {
                alive = false;
            } else if (registry_count != 0u) {
                alive = false;
                uint32_t slot = (node_handle * 2654435761u) & kRegistryHashMask;
                for (uint32_t p = 0u; p < kRegistryHashCap; ++p) {
                    const uint32_t key = registry_table[slot].instance;
                    if (key == 0u) {
                        break;
                    }
                    if (key == node_handle) {
                        alive = registry_table[slot].working != 0u;
                        break;
                    }
                    slot = (slot + 1u) & kRegistryHashMask;
                }
            }
        }

        // Whether this node owns a guest render twin (`CParticleGroup` at `*(node+0x16C)` for
        // `0x82006718` billboard emitters, or `CTrailGroup` at `*(node+0x1CC)` for `0x82006CD0`
        // trail emitters), even on frames where the twin currently holds 0 active quads.
        const uint32_t node_vt = swap_u32(hdr[0]);
        bool has_guest_twin = false;
        if (node_vt == refii::guest::Address(0x82006718u)) {
            const uint32_t holder = swap_u32(ext[(0x16Cu - 0x14Cu) >> 2]);
            has_guest_twin = plausible(holder) &&
                             read32(holder) == refii::guest::Address(0x82001AC0u) &&
                             plausible(read32(holder + 8u));
        } else if (node_vt == refii::guest::Address(0x82006CD0u)) {
            const uint32_t trail = read32(node + 0x1CCu);
            has_guest_twin = plausible(trail) &&
                             read32(trail) == refii::guest::Address(0x82001AA8u);
        }

        if (!is_root && !alive && !has_guest_twin) {
            continue;
        }

        // `node + 0x20` is the node's OWN transform, row-major — rows 0..2 the basis, row 3 the
        // translation with w = 1.0. It is WORLD only on a root: `sub_832295F0` composes a node's
        // world as +0x70 (`sub_821DA198`) concatenated up the +240 parent chain, and a root has
        // no parent. The host places effects from roots alone. Row 3 aliases
        // `node + 0x50`, the destination of the position setter `sub_832325A8`
        // (`stvx128 v12, r31, r24` with r24 = 0x50, after `stb r28, 0xB0(r31)`). The
        // orientation setter `sub_83231C40` writes the quaternion at `+0x10` and rebuilds these
        // rows; the per-tick writers land here too.
        float world[16];
        bool stated_finite = true;
        for (int wi = 0; wi < 16; ++wi) {
            world[wi] = swap_f32(hdr[(0x20u >> 2) + static_cast<uint32_t>(wi)]);
            if (!std::isfinite(world[wi])) {
                stated_finite = false;
            }
        }

        // A torn or uncomposed matrix is refused and counted. The vector is read without a
        // lock, so a node retired mid-walk can hand back anything; a never-composed node
        // carries an all-zero matrix, not an identity.
        if (!stated_finite || (world[0] == 0.0f && world[5] == 0.0f && world[10] == 0.0f)) {
            g_fx_refused_transforms.fetch_add(1u, std::memory_order_relaxed);
            continue;
        }

        // Rows 0..2 carry the node's scale; the caller wants a rotation, so hand over the rows
        // normalised and let it build the basis.
        uint32_t* row = out + written * kStride;
        row[0] = node;
        row[1] = name_hash;

        // THE EFFECT INSTANCE THIS NODE BELONGS TO. One effect is many nodes — `sub_83233300`
        // builds one instance per entity in each type-vector plus a synthetic root for each, so
        // the beehive's six (spline, emitter) vectors are eighteen instances of one effect. They
        // all share this handle, and without it the host draws the whole effect once per node.
        const uint32_t handle = node_handle;
        row[16] = handle;

        row[2] = (alive || is_root ? 1u : 0u) | (hdr_bytes[0xB0u] != 0u ? 2u : 0u) |
                 (emitting ? 4u : 0u) | (is_root ? 8u : 0u) | (has_guest_twin ? 16u : 0u);
        row[3] = live_particles;

        // The effect's intensity, `handle+52`. `sub_832323E0(inst, f)` stores it there
        // (0x832323f8 `stfs f31, 0x34(r28)`) and into every element's +408 (0x832324a8), and
        // the spawn routines bake it into each new particle (`sub_82A03D58` 0x82a04090 →
        // `sub_83228588` 0x832285f4, particle+0x48). The breadcrumber drives it every tick.
        // 1.0 is the value an untouched instance carries.
        // The element's alpha/intensity lives at `node + 408` (`+0x198`, written by `SetAlpha`
        // `sub_832323E0` at 0x832324a8 on every Type 0 and Type 9 emitter element, whereas
        // `handle + 52` can remain 0 on pooled spell handles while elements carry non-zero alpha).
        float intensity = 1.0f;
        if (!is_root && (type_id == 0u || type_id == 9u)) {
            const float elem_alpha = swap_f32(ext[(0x198u - 0x14Cu) >> 2]);
            if (std::isfinite(elem_alpha)) {
                intensity = elem_alpha;
            }
        } else if (plausible(handle)) {
            const float stated = readf(handle + 52u);
            if (std::isfinite(stated)) {
                intensity = stated;
            }
        }

        {
            uint32_t bits;
            std::memcpy(&bits, &intensity, sizeof(bits));
            row[17] = bits;
        }

        // The element's scale, +412: `sub_83232290(inst, s)` (Lua `ParticleEmitter.SetScale`,
        // `ParticleAttacher.SetParticleScale`, the spell-cast action's `ParticleScale`) calls
        // every element's vtable slot 11 and `sub_83232108` reads it back from +412 — the
        // scalar the renderer folds into g_KeyFrameGlobalScales (binding 338). Meaningful on
        // a standard emitter only; the host decides by the node's type through the bank.
        // The fade-out: `KillParticleWithFadeOut` / `FadeParticles` set +192 = +196 =
        // frames (`sub_83228F00`), +196 counts down, and `sub_83228B48` multiplies the
        // element's intensity by +196/+192 (1.0 while +196 < 0, 0 when +192 == 0).
        {
            const float scale = swap_f32(ext[(0x19Cu - 0x14Cu) >> 2]);
            const int32_t fade_len = static_cast<int32_t>(swap_u32(hdr[192u >> 2]));
            const int32_t fade_left = static_cast<int32_t>(swap_u32(hdr[196u >> 2]));
            float fade = 1.0f;
            if (fade_left >= 0) {
                fade = fade_len > 0 ? static_cast<float>(fade_left) / static_cast<float>(fade_len) : 0.0f;
                if (fade > 1.0f) {
                    fade = 1.0f;
                }
            }

            uint32_t bits;
            std::memcpy(&bits, &scale, sizeof(bits));
            row[18] = bits;
            std::memcpy(&bits, &fade, sizeof(bits));
            row[19] = bits;
        }

        // WHOSE EFFECT. The handle (the ParticleSystemEntityInstance) keeps at +0x28 a pointer
        // to its emitter component's interface sub-object (`*(PSEI+40) = comp + 12`,
        // sub_82569C28 0x82569cbc; 0 when the emitter is spell-owned or disabled), whose first
        // word is the interface vtable the component's constructor writes (off_820C3158,
        // sub_82569900 0x82569948). The component (12 before it) keeps its owner entity at +4
        // (0x82569928) and, when the effect entity was attached to another, that target's
        // weak-ref box at +0x20 (sub_8256A0F0 0x8256a150). A vortex's orb reports the vortex
        // entity, a fireball's shot effects the shot entity.
        {
            uint32_t owner = 0u;
            uint32_t attached = 0u;
            if (plausible(handle)) {
                const uint32_t iface = read32(handle + 0x28u);
                if (plausible(iface) && iface >= 12u &&
                    read32(iface) == refii::guest::Address(0x820C3158u)) {
                    const uint32_t component = iface - 12u;
                    const uint32_t stated = read32(component + 4u);
                    owner = plausible(stated) ? stated : 0u;
                    const uint32_t box = read32(component + 0x20u);
                    const uint32_t target = plausible(box) ? read32(box) : 0u;
                    attached = plausible(target) ? target : 0u;
                }
            }
            row[20] = owner;
            row[21] = attached;
        }

        const float* translation = world + 12;
        for (int axis = 0; axis < 3; ++axis) {
            uint32_t bits;
            std::memcpy(&bits, translation + axis, sizeof(bits));
            row[4 + axis] = bits;
        }

        for (int r = 0; r < 3; ++r) {
            for (int c = 0; c < 3; ++c) {
                uint32_t bits;
                std::memcpy(&bits, world + r * 4 + c, sizeof(bits));
                row[7 + r * 3 + c] = bits;
            }
        }

        // Runtime spline override endpoints on Type 5 `CParticleSplineNode` (`vtable 0x820058C8`).
        // Multi-dummy weapon effects (`CAugmentationComponent::Update` -> `sub_8256A508` ->
        // `sub_8256AB08` -> `sub_8322E858`) set the effect root's rotation to identity at
        // `point[0]` ("Weapon.Weapon.Hold") and write the world-space dummy endpoints into the
        // spline node's override vector (`begin` at +0x14C, `end` at +0x150, 16-byte stride) with
        // override flag `*(uint8_t*)(node + 0x158) = 1`. Non-root spline nodes do not use
        // `row[7..15]` (`Rows`) or `row[18]` (`Scale`), so we export 2..3 override world points in
        // `row[7..15]` and the point count in `row[18]`.
        if (!is_root && node_vt == refii::guest::Address(0x820058C8u) &&
            read8(node + 0x158u) != 0u) {
            const uint32_t sp_begin = read32(node + 0x14Cu);
            const uint32_t sp_end = read32(node + 0x150u);
            if (plausible(sp_begin) && sp_end > sp_begin && ((sp_end - sp_begin) & 0xFu) == 0u) {
                const uint32_t sp_count = (sp_end - sp_begin) >> 4;
                if (sp_count >= 2u && sp_count <= 3u) {
                    float pts[9] = {};
                    bool sp_finite = true;
                    for (uint32_t p = 0u; p < sp_count; ++p) {
                        for (uint32_t axis = 0u; axis < 3u; ++axis) {
                            const float v = readf(sp_begin + p * 16u + axis * 4u);
                            if (!std::isfinite(v)) {
                                sp_finite = false;
                            }
                            pts[p * 3u + axis] = v;
                        }
                    }
                    if (sp_finite) {
                        row[2] |= 32u;
                        const float count_f = static_cast<float>(sp_count);
                        uint32_t count_bits;
                        std::memcpy(&count_bits, &count_f, sizeof(count_bits));
                        row[18] = count_bits;
                        for (int i = 0; i < 9; ++i) {
                            uint32_t bits;
                            std::memcpy(&bits, &pts[i], sizeof(bits));
                            row[7 + i] = bits;
                        }
                    }
                }
            }
        }
        // Type 9 `CParticleSplineEmitterNode`: world-space beam/circle spline points live in the
        // vector at `node + 0x1C8..0x1CC` (16-byte stride) gated by `*(uint8_t*)(node + 0x1B0) != 0`
        // (`BeamSubmitMode2` 0x82A060A4..0x82A060DC). Flag 128 (`SplineStated`) tells the host to
        // fetch up to 512 points via `RefiiHostGetFxSpline(node, ...)`; flag 2048 (`TrailReset`)
        // tells the host the beam has no valid baseline yet.
        else if (!is_root && type_id == 9u) {
            const bool sp_active = read8(node + 0x1B0u) != 0u;
            const uint32_t sp_begin = read32(node + 0x1C8u);
            const uint32_t sp_end = read32(node + 0x1CCu);
            bool valid_beam_spline = false;
            if (sp_active && sp_begin >= 0x1000u && sp_end > sp_begin && ((sp_end - sp_begin) & 0xFu) == 0u) {
                const uint32_t sp_count = (sp_end - sp_begin) >> 4;
                if (sp_count >= 2u && sp_count <= 512u &&
                    (uint64_t)sp_begin + (uint64_t)sp_count * 16ull <= 0x100000000ull) {
                    const uint32_t last_off = (sp_count - 1u) * 16u;
                    valid_beam_spline =
                        std::isfinite(readf(sp_begin + 0u)) &&
                        std::isfinite(readf(sp_begin + 4u)) &&
                        std::isfinite(readf(sp_begin + 8u)) &&
                        std::isfinite(readf(sp_begin + last_off + 0u)) &&
                        std::isfinite(readf(sp_begin + last_off + 4u)) &&
                        std::isfinite(readf(sp_begin + last_off + 8u));
                }
            }
            row[2] |= valid_beam_spline ? 128u : 2048u;
        }
        // Current-frame double-trail (kind == 3) and guest-driven single-trail (kind == 2)
        // endpoints on Type 0 standard emitter nodes. Read the simulation ring directly at
        // `d = *(node + 0x168)` (`sys_def = *(node + 0x170)`, `sys_mode = *(sys_def + 0x20)`) so
        // trails at 10..15m (such as max-range magic circles) keep streaming and resetting even
        // when the guest culls off-frustum render twins, falling back to the render twin if needed.
        else if (!is_root) {
            uint32_t kind = 0u;
            uint32_t sim_d = 0u;
            uint32_t twin_n = 0xFFFFu;
            if (type_id == 0u) {
                const uint32_t sys_def = swap_u32(ext[(0x170u - 0x14Cu) >> 2]);
                const uint32_t sys_mode = plausible(sys_def) ? read32(sys_def + 0x20u) : 0u;
                if (sys_mode == 3u || sys_mode == 2u) {
                    kind = sys_mode;
                    sim_d = swap_u32(ext[(0x168u - 0x14Cu) >> 2]);
                }
            }

            if ((!plausible(sim_d) || kind == 0u) && twin_handles != 0u) {
                const uint32_t holder = swap_u32(ext[(0x16Cu - 0x14Cu) >> 2]);
                if (plausible(holder) && read32(holder) == holder_vtable) {
                    const uint32_t proxy = read32(holder + 24u);
                    const uint32_t twin_handle = plausible(proxy) ? read32(proxy + 4u) : twin_handles;
                    const uint32_t twin = twin_handle < twin_handles ? read32(twin_table + twin_handle * 4u) : 0u;
                    if (plausible(twin) && read32(twin + 16u) == twin_handle) {
                        const uint32_t twin_kind = read32(twin + 240u);
                        if (twin_kind == 3u || twin_kind == 2u) {
                            kind = twin_kind;
                            twin_n = read32(twin + 176u);
                            const uint32_t shared = read32(twin + 180u);
                            if (!plausible(sim_d) && plausible(shared)) {
                                sim_d = read32(shared + 4u);
                            }
                        }
                    }
                }
            }

            const auto valid_ring = [&](uint32_t d, uint32_t& ring, uint32_t& head, uint32_t& mask, uint32_t& cnt) {
                if (!plausible(d)) {
                    return false;
                }
                ring = read32(d + 8u);
                const uint32_t ring_end = read32(d + 12u);
                head = read32(d + 20u);
                mask = read32(d + 32u);
                cnt = read32(d + 36u);
                if (ring < 0x1000u || mask == 0u || mask > 4095u || ((mask & (mask + 1u)) != 0u)) {
                    return false;
                }
                const uint64_t expected_end = (uint64_t)ring + (uint64_t)(mask + 1u) * 32ull;
                if (expected_end > 0x100000000ull || (ring_end != 0u && (uint64_t)ring_end != expected_end)) {
                    return false;
                }
                return cnt <= (mask + 1u);
            };

            if (kind == 3u) {
                uint32_t ring = 0u, head = 0u, mask = 0u, cnt = 0u;
                if (!valid_ring(sim_d, ring, head, mask, cnt) || twin_n < 2u || cnt < 2u) {
                    row[2] |= 2048u;
                } else {
                    row[2] |= 4096u;
                    const uint32_t idx = (head + cnt - 1u) & mask;
                    const uint32_t entry = ring + idx * 32u;
                    const float ax = readf(entry + 0u), ay = readf(entry + 4u), az = readf(entry + 8u);
                    const float bx = readf(entry + 16u), by = readf(entry + 20u), bz = readf(entry + 24u);
                    const float dx = ax - bx, dy = ay - by, dz = az - bz;
                    const float span_sq = dx * dx + dy * dy + dz * dz;
                    if (std::isfinite(ax) && std::isfinite(ay) && std::isfinite(az) &&
                        std::isfinite(bx) && std::isfinite(by) && std::isfinite(bz) &&
                        span_sq > 1e-6f && span_sq <= 36.0f) {
                        row[2] |= 512u;
                        const float pts[6] = { ax, ay, az, bx, by, bz };
                        for (int k = 0; k < 6; ++k) {
                            uint32_t bits;
                            std::memcpy(&bits, &pts[k], sizeof(bits));
                            row[7 + k] = bits;
                        }
                        const uint32_t cnt16 = cnt > 0xFFFFu ? 0xFFFFu : cnt;
                        const uint32_t n16 = twin_n != 0xFFFFu ? (twin_n > 0xFFFFu ? 0xFFFFu : twin_n) : cnt16;
                        row[13] = (n16 << 16u) | cnt16;
                        row[14] = (head + cnt) & mask;
                        row[15] = read32(entry + 28u);
                    }
                }
            } else if (kind == 2u) {
                const float loc_sq = world[12] * world[12] + world[13] * world[13] + world[14] * world[14];
                if (loc_sq > 0.0625f) {
                    uint32_t ring = 0u, head = 0u, mask = 0u, cnt = 0u;
                    if (!valid_ring(sim_d, ring, head, mask, cnt) || twin_n < 2u || cnt < 2u) {
                        row[2] |= 2048u;
                    } else {
                        const uint32_t idx = (head + cnt - 1u) & mask;
                        const uint32_t entry = ring + idx * 32u;
                        const float ax = readf(entry + 0u), ay = readf(entry + 4u), az = readf(entry + 8u);
                        if (std::isfinite(ax) && std::isfinite(ay) && std::isfinite(az)) {
                            row[2] |= 1024u;
                            const float pts[3] = { ax, ay, az };
                            for (int k = 0; k < 3; ++k) {
                                uint32_t bits;
                                std::memcpy(&bits, &pts[k], sizeof(bits));
                                row[7 + k] = bits;
                            }
                            row[10] = read32(entry + 20u);
                            row[11] = 0u;
                            row[12] = 0u;
                            const uint32_t cnt16 = cnt > 0xFFFFu ? 0xFFFFu : cnt;
                            const uint32_t n16 = twin_n != 0xFFFFu ? (twin_n > 0xFFFFu ? 0xFFFFu : twin_n) : cnt16;
                            row[13] = (n16 << 16u) | cnt16;
                            row[14] = (head + cnt) & mask;
                            row[15] = 0u;
                        }
                    }
                }
            }
        }

        {
            const float white = 1.0f;
            uint32_t bits;
            std::memcpy(&bits, &white, sizeof(bits));
            for (uint32_t lane = 22u; lane < 26u; ++lane) {
                row[lane] = bits;
            }
            row[26] = 0u;
        }

        ++written;
    }

    return written;
}

/// The render scene's DISPLACEMENT QUADS (typed list type 29, ctor `sub_82A4B9A8`, vtable
/// 0x820F72F0): screen-space quads the displacement renderer draws with VS 176 / PS 177 (a textured
/// quad) — as shipped only the drunk warp (`sub_822B62F0`: "Art\GUI\HUD\FXT_Fullscreen_Drunk",
/// full screen, while the drunkenness stat is past its threshold). Per quad 16 floats, from the
/// fields message 35 sets (`sub_82A81FB0`): [0..3] x0 y0 x1 y1 pixels (+76..+88), [4] z (+92),
/// [5] rotation (+96), [6..13] the corners' uv (+100..+128, in the draw's v0..v3 order), [14..15]
/// the guest's screen size (`0x834A5FE8` / +4, what the draw's g_ScreenToViewportTransform divides
/// by). out[0] = quads; returns the floats written, 0 when the scene is not up.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetDisplacementQuads(float* out, uint32_t capacity) {
    if (out == nullptr || capacity < 1u) {
        return 0u;
    }
    out[0] = 0.0f;
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0u;
    }
    const uint32_t scene = ClassicThemeScene(base);
    if (scene == 0u) {
        return 0u;
    }
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; };
    const uint32_t screen = refii::guest::Address(0x834A5FE8u);
    const float width = static_cast<float>(static_cast<int32_t>(GuestWordAt(base, screen)));
    const float height = static_cast<float>(static_cast<int32_t>(GuestWordAt(base, screen + 4u)));
    const uint32_t list = scene + 3412u;
    const uint32_t nodes_begin = GuestWordAt(base, list + 4u);
    const uint32_t nodes_end = GuestWordAt(base, list + 8u);
    if (!plausible(nodes_begin) || nodes_end < nodes_begin || nodes_end - nodes_begin > 48u * 24u) {
        return 1u;
    }
    uint32_t quads = 0u;
    uint32_t used = 1u;
    for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
        if (GuestWordAt(base, node) != 29u) {
            continue;
        }
        const uint32_t objects_begin = GuestWordAt(base, node + 12u);
        const uint32_t objects_end = GuestWordAt(base, node + 16u);
        if (!plausible(objects_begin) || objects_end < objects_begin || objects_end - objects_begin > 4096u) {
            continue;
        }
        for (uint32_t at = objects_begin; at + 4u <= objects_end && used + 16u <= capacity; at += 4u) {
            const uint32_t quad = GuestWordAt(base, at);
            if (!plausible(quad)) {
                continue;
            }
            float* q = out + used;
            for (uint32_t k = 0; k < 6u; ++k) {
                const uint32_t bits = GuestWordAt(base, quad + 76u + k * 4u);
                std::memcpy(q + k, &bits, sizeof(float));
            }
            for (uint32_t k = 0; k < 8u; ++k) {
                const uint32_t bits = GuestWordAt(base, quad + 100u + k * 4u);
                std::memcpy(q + 6u + k, &bits, sizeof(float));
            }
            q[14] = width;
            q[15] = height;
            used += 16u;
            ++quads;
        }
    }
    out[0] = static_cast<float>(quads);
    return used;
}


/// THE WORLD ICONS AS THE GUEST STATES THEM: every row comes from the shared table
/// (core/payload_bridge.h, src/runtime/src/core/stated_world_icons.cpp) that
/// Fable2/src/vfs/src/hooks/world_icon_hooks.cpp fills at the icons' own entries — their Init, their
/// SetType / SetColour / SetText, each Update the prompt manager runs, and the destructor. Nothing
/// here reads guest memory, and nothing walks the manager's vector.
/// The WORLD ICON queue — the channel property income and every scripted `GUI.AddWorldIcon`
/// travel on.
///
/// `wim = *(*(GUI+32)+28)` is the WorldIconManager; `sub_823062F0`, the Lua `AddWorldIcon`
/// native, calls into its request entry `sub_823DD6B0(wim, name, entity, text, iconType)`.
///
/// Two gates decide whether anything is ever queued, and both come back here:
///
///  * `wim+48` — the master enable. The ctor `sub_823DD248` clears it; only the HUD load path
///    arms it (`sub_823CA428`), and only if `sub_828254D8` binds EXACTLY 16 elements through
///    binding registry 7. Zero means `sub_823DD860` rejects every request.
///  * `CECMoney+20` (`ShowIncomeIcon`, component id 81 on the hero) — the income payout
///    `sub_8242E578` only labels the icon type 37 (`GUI_SCREEN_INCOME`) when this is set.
///
/// The queue itself is a 48-byte record vector at `wim+32` (begin +36, end +40): `+8` the
/// anchor entity, `+12` the amount LHString, `+16` the icon type (37 property income,
/// 36 gold change), `+32` a 16-byte position offset.
///
/// Returns the number of records written; `out_flags` bit 0 is the master enable and bit 1
/// is ShowIncomeIcon.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetWorldIcons(uint32_t* out_flags, uint32_t* out_types,
                                                      uint32_t* out_entities, uint32_t max_icons) {
    if (out_flags != nullptr) *out_flags = 0;

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) return 0;
    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) return 0;

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t gui = read32(refii::guest::Address(0x83496B08u));
    if (!plausible(gui) || read32(gui) != refii::guest::Address(0x82001610u)) return 0;

    const uint32_t hud = read32(gui + 32u);
    if (!plausible(hud)) return 0;

    const uint32_t wim = read32(hud + 28u);
    if (!plausible(wim)) return 0;

    uint32_t flags = GuestByteAt(base, wim + 48u) != 0u ? 1u : 0u;

    // ShowIncomeIcon, off the hero's money component: the pause-tab predicate's hero chain,
    // then component id 81 (`CECMoney`) via the sorted {id, ptr} pairs at entity+0x48..+0x4C.
    const uint32_t game_root = read32(refii::guest::Address(0x83496AB8u));
    const uint32_t game = plausible(game_root) ? read32(game_root + 12u) : 0u;
    const uint32_t session = plausible(game) ? read32(game + 0x8Cu) : 0u;
    const uint32_t player_map = plausible(game) ? read32(game + 0x9Cu) : 0u;
    if (plausible(session) && plausible(player_map)) {
        const uint32_t key =
            (GuestByteAt(base, session + 0x34u) != 0u && GuestByteAt(base, session + 0x35u) != 0u) ? 1u : 2u;
        uint32_t entry = read32(player_map + 8u);
        const uint32_t entries_end = read32(player_map + 12u);
        uint32_t hero = 0;
        if (plausible(entry) && entries_end >= entry && (entries_end - entry) <= 12u * 64u) {
            for (; entry < entries_end; entry += 12u) {
                if (read32(entry) == key) {
                    const uint32_t record = read32(entry + 4u);
                    const uint32_t control = plausible(record) ? read32(record + 16u) : 0u;
                    hero = plausible(control) ? read32(control) : 0u;
                    break;
                }
            }
        }

        if (plausible(hero)) {
            const uint32_t pairs = read32(hero + 0x48u);
            const uint32_t pairs_end = read32(hero + 0x4Cu);
            if (plausible(pairs) && pairs_end >= pairs && (pairs_end - pairs) <= 8u * 512u) {
                for (uint32_t at = pairs; at < pairs_end; at += 8u) {
                    if (read32(at) == 81u) {
                        const uint32_t money = read32(at + 4u);
                        if (plausible(money) && GuestByteAt(base, money + 20u) != 0u) flags |= 2u;
                        break;
                    }
                }
            }
        }
    }

    // How many of the guest's own icon elements are lit, in bits 8..15. The guest draws these
    // itself: `sub_82825618` claims a free slot out of the 16-element pool `sub_828254D8`
    // bound from binding registry 7 and marks it busy at +48; the per-frame update
    // `sub_82824D60` projects the anchor and writes the element's position via
    // `sub_824251E0(*(slot+0), presentation, x, y, z)`. Types 35/52/53 have dedicated elements
    // rather than a pool slot and are counted in bits 16..18.
    //
    // Packed into the existing flags word: a new out parameter would be an ABI break.
    const uint32_t kIconPool = refii::guest::Address(0x8349BC80u);
    const uint32_t kIconPoolEnd = refii::guest::Address(0x8349C080u);
    uint32_t lit = 0;
    for (uint32_t slot = kIconPool; slot < kIconPoolEnd; slot += 64u) {
        if (GuestByteAt(base, slot + 48u) != 0u) ++lit;
    }
    flags |= (lit & 0xFFu) << 8;

    const uint32_t kIconSingles[3] = {refii::guest::Address(0x8349C080u), refii::guest::Address(0x8349C0C0u), refii::guest::Address(0x8349C100u)};
    for (uint32_t i = 0; i < 3u; ++i) {
        if (GuestByteAt(base, kIconSingles[i] + 48u) != 0u) flags |= 1u << (16u + i);
    }

    if (out_flags != nullptr) *out_flags = flags;

    const uint32_t begin = read32(wim + 36u);
    const uint32_t end = read32(wim + 40u);
    if (!plausible(begin) || end < begin) return 0;

    const uint32_t count = (end - begin) / 48u;
    const uint32_t wanted = count < max_icons ? count : max_icons;
    for (uint32_t i = 0; i < wanted; ++i) {
        const uint32_t record = begin + (i * 48u);
        if (out_types != nullptr) out_types[i] = read32(record + 16u);
        if (out_entities != nullptr) out_entities[i] = read32(record + 8u);
    }

    return count;
}

}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2FxTwinTable(const uint8_t* base, uint32_t* out_table, uint32_t* out_end) {
    if (base == nullptr) {
        return 0u;
    }
    const uint32_t table = GuestWordAt(base, refii::guest::Address(0x8349F7ACu));
    if (table < 0x10000u || table >= 0xC0000000u) {
        return 0u;
    }
    *out_table = table;
    *out_end = 0u;
    return 1u;
}

}  // namespace refii::fable2::bridge
