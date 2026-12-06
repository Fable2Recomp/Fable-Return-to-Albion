// refii - Fable 2 host bridge atmosphere, theme, light halo, and Classic scene light feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace refii::fable2::bridge {

/// The render scene the classic theme lives in: `*(0x8349F79C)[owner+4]`, with owner reached from
/// the game mode (`*(0x83496AB8)+12 -> +88 -> +4 -> +92`). 0 when the world is not up.
uint32_t ClassicThemeScene(const uint8_t* base) {
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const uint32_t mode = read32(refii::guest::Address(0x83496AB8u));
    const uint32_t a = plausible(mode) ? read32(mode + 12u) : 0u;
    const uint32_t b = plausible(a) ? read32(a + 88u) : 0u;
    const uint32_t wg = plausible(b) ? read32(b + 4u) : 0u;
    const uint32_t owner = plausible(wg) ? read32(wg + 92u) : 0u;
    const uint32_t scenes = read32(refii::guest::Address(0x8349F79Cu));
    if (!plausible(owner) || !plausible(scenes)) {
        return 0u;
    }
    const uint32_t scene_index = read32(owner + 4u);
    const uint32_t scene = scene_index < 4096u ? read32(scenes + scene_index * 4u) : 0u;
    return plausible(scene) ? scene : 0u;
}

}  // namespace refii::fable2::bridge

namespace {

/// The environment-theme STACK — what the guest has pushed over the day set this tick, each
/// theme by name and at the weight the guest is blending it at.
///
/// Every full-screen effect the game has is a theme on this stack: Time Control pushes
/// `EnvThemeSlowTime2` (`sub_827EC460`: `sub_82549640(mgr, name, 0.5, -1.0, 0.5)` then
/// `sub_82549810(mgr, name, 1.0, 0.5)` — in over half a second, held, and `sub_827EBB70` fades
/// it out over the spell's last half second), spell charging pushes `EnvThemeChargingLo/Hi`,
/// the banshee `BansheeAttackHigh`. The guest's own compose (`sub_8218EAF8`) lerps each stated
/// slot of each theme over its base at these weights; the host does the same over ITS base, so
/// nothing changes while the stack is empty and the stated weights alone decide the effect.
///
/// The walk is the manager's intrusive list (`sub_82549640` inserts at `mgr+164`, the tick
/// `sub_822C0E08` iterates it): `S = *(mgr+168)` is the sentinel, `node = *S`, `node = *node`
/// until it returns to S; the record starts at `node+8` — `+0` a refcounted name string
/// (`sub_822651A0` copies the pointer, characters at `*name`), `+4` the theme block, `+8` the
/// current weight, `+12` the target (`sub_8254A260` 0x8254a260: `+8 = 0`, `+12 = target`,
/// `+16 = hold ticks`, `+24 = Δ/tick`, `+28 = fade Δ/tick`). The name's FNV-1 is the theme's
/// GDB record hash (`sub_825483B8` resolves it the same way), which is what the host extracts
/// the theme by. `mgr = *(world+0x50)`, the object RefiiHostGetWeather already walks.
///
/// Writes 3 words per entry — name hash, weight bits, target bits — up to `max_entries`.
/// Returns the entries written; 0 while the world is unbuilt or the list is empty.
static uint32_t ReadThemeList(uint32_t* out_words, uint32_t max_entries, uint32_t sentinel_offset);

static uint32_t ReadThemeList(uint32_t* out_words, uint32_t max_entries, uint32_t sentinel_offset) {
    if (out_words == nullptr || max_entries == 0u) {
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

    const auto load_be32 = [base](uint32_t guest_address) { return GuestWordAt(base, guest_address); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xE0000000u; };

    const uint32_t root = load_be32(refii::guest::Address(0x83496AB8u));
    if (root == 0u) {
        return 0u;
    }
    const uint32_t x = load_be32(root + 0x0Cu);
    if (x == 0u) {
        return 0u;
    }
    const uint32_t y = load_be32(x + 0x58u);
    if (y == 0u) {
        return 0u;
    }
    const uint32_t world = load_be32(y + 0x04u);
    if (world == 0u) {
        return 0u;
    }
    const uint32_t theme_manager = load_be32(world + 0x50u);
    if (!plausible(theme_manager)) {
        return 0u;
    }

    const uint32_t sentinel = load_be32(theme_manager + sentinel_offset);
    if (!plausible(sentinel)) {
        return 0u;
    }

    uint32_t written = 0u;
    uint32_t node = load_be32(sentinel);
    // A theme stack deeper than this is a torn read, not a stack.
    for (uint32_t guard = 0; guard < 32u && plausible(node) && node != sentinel; ++guard) {
        const uint32_t record = node + 8u;
        const uint32_t name = load_be32(record);
        const uint32_t characters = plausible(name) ? load_be32(name) : 0u;
        char name_buf[96] = {};
        size_t name_len = 0u;
        if (plausible(characters)) {
            CopyGuest(base, characters, name_buf, sizeof(name_buf));
            name_len = strnlen(name_buf, sizeof(name_buf));
        }

        const uint32_t weight_bits = load_be32(record + 8u);
        const uint32_t target_bits = load_be32(record + 12u);
        float weight = 0.0f;
        std::memcpy(&weight, &weight_bits, sizeof(weight));
        if (name_len > 0u && std::isfinite(weight) && written < max_entries) {
            uint32_t name_hash = 0x811C9DC5u;
            for (size_t i = 0u; i < name_len; ++i) {
                name_hash = (name_hash * 0x01000193u) ^ static_cast<uint8_t>(name_buf[i]);
            }
            out_words[written * 3u] = name_hash;
            out_words[(written * 3u) + 1u] = weight_bits;
            out_words[(written * 3u) + 2u] = target_bits;
            ++written;
        }

        node = load_be32(node);
    }

    return written;
}

}  // namespace

extern "C" {

/// The guest's live world clock — `GameTimeManager`'s day fraction.
///
/// THE SKY AND THE LIGHTING HAVE TO FOLLOW THIS OR THEY FOLLOW NOTHING. Everything the host
/// draws from the environment theme — sun direction, sun colour, ambient, fog, cloud tint — is
/// selected and blended by a day fraction, and until this existed that fraction was whatever
/// day-set entry happened to be chosen at level load, frozen for the lifetime of the region.
///
/// The object names itself: `sub_82515D98` serialises it under the class tag "GameTimeManager"
/// and passes each field beside its own literal — "Time" at +4, "DayCount" at +8, "TimeStep" at
/// +12. The Lua binding registrar agrees independently, `Timing.GetTimeOfDay` being
/// `sub_8288B918`: `return *(float *)(a1 + 4);`.
///
/// The chain was read out of `sub_8218EAF8`, the day-set theme evaluator, which is the caller
/// that hands the fraction to `sub_8218E2F0`:
///
///     8218eb24  lwz  r9, 0xC(r11)     ; root  -> X
///     8218eb34  lwz  r8, 0x58(r9)     ; X+0x58 -> Y
///     8218eb38  lwz  r7, 4(r8)        ; Y+4    -> W
///     8218eb3c  lwz  r6, 0x14(r7)     ; W+0x14 -> T = GameTimeManager
///     8218eb40  lfs  f31, 4(r6)       ; T+4    = the day fraction
///
/// USING THE SAME CHAIN AS THE THEME SELECTOR IS THE POINT. `sub_821DF670` reaches the same T
/// by the same offsets to aim the sun, so a host that blends its themes on this value
/// reproduces the guest's own selection rather than approximating it.
///
/// THE CHAIN IS RE-WALKED EVERY CALL, NEVER CACHED. `sub_8234F320` stores T into W+0x14 after
/// virtually destroying whatever was there, and W's destructor writes a NULL back at
/// `0x823523D8` — so the whole subtree is torn down and rebuilt across a world re-init, and a
/// cached pointer would be a use-after-free rather than a stale number.
///
/// Returns 0 when the guest is absent or the chain has not been built yet; the outputs are
/// untouched in that case. Every link is checked because the pointer walk crosses objects the
/// guest itself only builds at game-database init.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetTimeOfDay(float* out_fraction, int32_t* out_day, int32_t* out_frozen,
                                                     int32_t* out_moon_phase) {
    // Moon phase: `Timing.GetMoonPhase` is `sub_825A1BF0`, `return *(u32*)(a1 + 56)` on this
    // same timing object. -1 means "not read"; values outside 0..7 are refused.
    if (out_moon_phase != nullptr) {
        *out_moon_phase = -1;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto load_be32 = [base](uint32_t guest_address) { return GuestWordAt(base, guest_address); };

    const uint32_t root = load_be32(refii::guest::Address(0x83496AB8u));
    if (root == 0) {
        return 0;
    }

    const uint32_t x = load_be32(root + 0x0Cu);
    if (x == 0) {
        return 0;
    }

    const uint32_t y = load_be32(x + 0x58u);
    if (y == 0) {
        return 0;
    }

    const uint32_t world = load_be32(y + 0x04u);
    if (world == 0) {
        return 0;
    }

    const uint32_t timing = load_be32(world + 0x14u);
    if (timing == 0) {
        return 0;
    }

    // THE VTABLE IS THE IDENTITY CHECK. 0x820BF8A8 is a one-slot vtable with exactly one
    // construction site in the whole image (0x8234F2C4), so nothing else can present it. Without
    // this a half-built chain hands back whatever the allocator left behind, and a garbage day
    // fraction reads as the sun being in the wrong place rather than as a bad pointer.
    if (load_be32(timing + 0x00u) != refii::guest::Address(0x820BF8A8u)) {
        return 0;
    }

    if (out_moon_phase != nullptr) {
        const uint32_t phase = load_be32(timing + 0x38u);
        if (phase <= 7u) {
            *out_moon_phase = static_cast<int32_t>(phase);
        }
    }

    const uint32_t raw_time = load_be32(timing + 0x04u);
    float fraction = 0.0f;
    std::memcpy(&fraction, &raw_time, sizeof(fraction));

    if (!(fraction >= 0.0f) || !(fraction < 1000.0f)) {
        // NaN or nonsense: the field is a plain float written without synchronisation, and a
        // torn or uninitialised read is better refused than propagated into the sun's angle.
        return 0;
    }

    // TRANSIENTLY >= 1.0 BY CONSTRUCTION. `sub_82298460` advances the fraction at 0x82298508 and
    // does not wrap it until 0x82298548, so a read landing in those sixteen instructions sees a
    // value past the end of the day. The guest's own wrap is a subtract of the truncated integer.
    fraction -= std::floor(fraction);

    if (out_fraction != nullptr) {
        *out_fraction = fraction;
    }

    if (out_day != nullptr) {
        *out_day = static_cast<int32_t>(load_be32(timing + 0x08u));
    }

    if (out_frozen != nullptr) {
        // T+0x24 is the count inside the "StopTimeTracker" at T+0x1C, and `sub_82298460` gates
        // the whole advance on it being zero.
        *out_frozen = load_be32(timing + 0x24u) != 0 ? 1 : 0;
    }

    return 1;
}

/// The guest's live precipitation — the four theme floats its rain and snow draws read.
///
/// THE GUEST HAS NO INDOOR TEST. Both draws gate on ONE value against `flt_820992D8`
/// (`3D 4C CC CD` = 0.05): snow on SnowSize (`0x821BDECC lvx128 v0, r6, 0x480` ...
/// `0x821BDF00 fcmpu cr6, f29, f0` / `bgt`), rain on RainDensity (`0x82280420 lvx128 v0, r6,
/// 0x4B0` ... `0x82280450 fcmpu cr6, f30, f0` / `ble` past the draw). No ceiling, portal,
/// raycast or room flag takes part. A building is dry because the painted day set under the
/// camera states no weather, the blend stack collapses and the record holds zeros — so a host
/// that draws weather from the LEVEL's day set alone rains indoors, and the fix is to read the
/// same blended record the guest reads.
///
/// The draws take a per-view render-thread copy of that record; the Lua native
/// `Weather::GetRainDensity` (`sub_8260DE88`) reads the game-side original directly, and its
/// chain is the one walked here:
///
///     8260de94  lwz  r11, dword_83496AB8   ; root
///     8260de98  lwz  r8, 0xC(r11)
///     8260de9c  lwz  r7, 0x58(r8)
///     8260dea0  lwz  r6, 4(r7)             ; World — the same W RefiiHostGetTimeOfDay reaches
///     8260dea4  lwz  r5, 0x50(r6)          ; environment theme manager
///     8260dea8  lwz  r4, 0xC(r5)           ; T, the blended record
///     8260deac  lvx128 v0, r4, 0x4B0       ; RainDensity.x
///
/// Theme values are float4 at a 16-byte stride with the value in .x; the descriptor order
/// SnowSize, SnowFallSpeed, RainSize, RainDensity is slots 71..74, i.e. T+0x480, +0x490,
/// +0x4A0, +0x4B0. The snow draw scales its sprite by the back-buffer width times +0x480
/// (`0x821BED00`) and puts +0x490 in the z of its velocity constant beside the wind
/// (`0x821BED50`), which is what fixes which of the two is the size.
///
/// Re-walked every call, never cached: the world subtree is torn down and rebuilt across a
/// world re-init. Returns 0 with the outputs untouched while the chain is unbuilt or a value
/// is not a sane float, so the caller keeps whatever it last had.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetWeather(float* out_snow_size, float* out_snow_fall_speed,
                                                   float* out_rain_size, float* out_rain_density) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto load_be32 = [base](uint32_t guest_address) { return GuestWordAt(base, guest_address); };

    const uint32_t root = load_be32(refii::guest::Address(0x83496AB8u));
    if (root == 0) {
        return 0;
    }

    const uint32_t x = load_be32(root + 0x0Cu);
    if (x == 0) {
        return 0;
    }

    const uint32_t y = load_be32(x + 0x58u);
    if (y == 0) {
        return 0;
    }

    const uint32_t world = load_be32(y + 0x04u);
    if (world == 0) {
        return 0;
    }

    const uint32_t theme_manager = load_be32(world + 0x50u);
    if (theme_manager == 0) {
        return 0;
    }

    const uint32_t blended = load_be32(theme_manager + 0x0Cu);
    if (blended == 0) {
        return 0;
    }

    float values[4] = {0.0f, 0.0f, 0.0f, 0.0f};
    static constexpr uint32_t kSlots[4] = {0x480u, 0x490u, 0x4A0u, 0x4B0u};
    for (int i = 0; i < 4; ++i) {
        const uint32_t raw = load_be32(blended + kSlots[i]);
        std::memcpy(&values[i], &raw, sizeof(values[i]));
        // The theme evaluator lerps authored 0..1-ish values; anything else is a torn read or
        // an unbuilt record, and is refused rather than turned into a blizzard.
        if (!(values[i] >= 0.0f) || !(values[i] <= 100.0f)) {
            return 0;
        }
    }

    if (out_snow_size != nullptr) {
        *out_snow_size = values[0];
    }
    if (out_snow_fall_speed != nullptr) {
        *out_snow_fall_speed = values[1];
    }
    if (out_rain_size != nullptr) {
        *out_rain_size = values[2];
    }
    if (out_rain_density != nullptr) {
        *out_rain_density = values[3];
    }

    return 1;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetThemeStack(uint32_t* out_words, uint32_t max_entries) {
    return ReadThemeList(out_words, max_entries, 168u);
}

/// The SCRIPT blend list — `EnvironmentTheme.BlendToEnvironmentTheme(name, weight, seconds)`
/// (`sub_82549B80`: find-or-insert in the list at `mgr+148`, sentinel `*(mgr+152)`), the
/// quest-stated looks: the Cursed Snowglobe's `PastMonochromeNoon`, combat failure, XP, the
/// balverine poison, Westcliff's night. `sub_8218EAF8` folds it as one group after the day set
/// and painted layers and BEFORE the stack: group weight `clamp(mgr+160)` (`sub_822C0E08`'s sum
/// of the node weights), each theme at its own weight. The list is saved with the game
/// (`sub_8254A090`, chunk "ScriptOverride"), so it is read here rather than hooked at the call.
/// Same node layout and output as RefiiHostGetThemeStack.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetThemeBlends(uint32_t* out_words, uint32_t max_entries) {
    return ReadThemeList(out_words, max_entries, 152u);
}

/// The command-stream rings, read-only. `sub_8222ABE0` blocks when the reader traps the
/// writer, and these four numbers per slot are the whole condition.
///
/// The frame-constant sources the title's render passes read, as host floats:
///   [0..3]    ambient light colour, `*(0x834A4D60)+208` (the second directional light, whose
///             colour is the theme's AMBIENT_COLOUR) -> PS c20 / VS c54 (`sub_821B1A88`)
///   [4..7]    its direction, `*(0x834A4D60)+304` (the sun's, as the light travels)
///             -> PS c23 = (-dir, 4), VS c19 = -dir (`sub_821B16F8`)
///   [8..11]   lightmap factor, `0x834A4D40`       -> PS c21 = (xyz, 1.3), VS c18 = (xyz, 2.86)
///   [12..15]  normal-map darkening, `0x834A4D50`  -> PS c22
///   [16..35]  atmosphere block, `0x834A0EC0`, 5 float4 -> PS c64..68 / VS c108..112
///             (filled by `sub_82263570` while the sky is on)
///   [36..131] the scene's THEME BLOCK, 24 float4 at scene+16: MAIN_LIGHT_COLOUR,
///             MAIN_LIGHT_SHADOWED, AMBIENT_COLOUR, LIGHTMAP_COLOUR, AMBIENT_NORMAL_MAP_
///             DARKENING_COLOUR, DISTANT_SHADOW_FACTOR, ENABLE_LIGHT_ZONE_SHADOW_CULLING,
///             SUN_INTENSITY, SKY_BETA_RAYLEIGH_MULTIPLIER, SKY_BETA_MIE_MULTIPLIER, SKY_COLOUR,
///             SKY_COMPLEMENTARY_COLOUR, SKY_COMPLEMENTARY_COLOUR_BIAS, SKY_SUNSET_COLOUR,
///             SKY_FOGGING_START, NEAR_DISTANCE, NEAR_DENSITY, FAR_DISTANCE, FAR_DENSITY,
///             CLOSE_FOG_COLOUR, CLOSE_FOG_MAX_DISTANCE, then tone mapping (`sub_83288CA0`'s
///             table; the render-side copy `sub_822AF480` writes at scene+16)
///   [132..135] the sun light's colour (twin+208), [136..139] its direction (twin+304),
///   [140] its shadow enable (byte twin+336), [141] intensity (twin+448), [142] twin+452,
///   [143] the scene's global mist strength (O+3040.x), [144..146] the wind direction and
///   [147] its speed (O+3384..3399).
/// The scene is `*(*(0x8349F79C) + 4*idx)` and the sun twin `*(*(0x8349F7AC) + 4*slot)`, with
/// idx = L+4 and slot = L+8 off the sky owner L = `*(wg+92)`,
/// wg = `*(*(*(*(0x83496AB8)+12)+88)+4)` (`sub_8234EF58`, `sub_825A14C0`).
///
/// THE SOURCES, NOT THE DEVICE: the passes copy these into the D3D constant shadow as they
/// run, and in this host they never run (the scene stream is drained, the twins are kept, the
/// pass bodies are not entered), so the shadow is zero while these are live. Returns the floats
/// written (148), or 0 when the lighting objects are not up yet; a missing scene or sun leaves
/// its part zero.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicFrame(float* out, uint32_t capacity) {
    constexpr uint32_t kFloats = 148u;
    if (out == nullptr || capacity < kFloats) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    for (uint32_t i = 0; i < kFloats; ++i) {
        out[i] = 0.0f;
    }
    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read_floats = [base](uint32_t at, float* to, uint32_t count) {
        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t bits = GuestWordAt(base, at + i * 4u);
            std::memcpy(to + i, &bits, sizeof(float));
        }
    };

    const uint32_t lighting = read32(refii::guest::Address(0x834A4D60u));
    if (!plausible(lighting)) {
        return 0;
    }
    read_floats(lighting + 208u, out, 4u);
    read_floats(lighting + 304u, out + 4, 4u);
    read_floats(refii::guest::Address(0x834A4D40u), out + 8, 4u);
    read_floats(refii::guest::Address(0x834A4D50u), out + 12, 4u);
    read_floats(refii::guest::Address(0x834A0EC0u), out + 16, 20u);

    // The sky owner, through the game mode's world graphics.
    const uint32_t mode = read32(refii::guest::Address(0x83496AB8u));
    if (!plausible(mode)) {
        return kFloats;
    }
    const uint32_t a = read32(mode + 12u);
    const uint32_t b = plausible(a) ? read32(a + 88u) : 0u;
    const uint32_t wg = plausible(b) ? read32(b + 4u) : 0u;
    const uint32_t owner = plausible(wg) ? read32(wg + 92u) : 0u;
    if (!plausible(owner)) {
        return kFloats;
    }

    const uint32_t scene_index = read32(owner + 4u);
    const uint32_t scenes = read32(refii::guest::Address(0x8349F79Cu));
    if (plausible(scenes) && scene_index < 4096u) {
        const uint32_t scene = read32(scenes + scene_index * 4u);
        if (plausible(scene)) {
            read_floats(scene + 16u, out + 36, 96u);
            // [143] the scene's global mist strength (O+3040.x), the mist binder's factor.
            read_floats(scene + 3040u, out + 143, 1u);
            // [144..146] the wind's unit direction and [147] its speed (O+3384..3399, the wind
            // object's command `sub_8229B798`): the tree and grass sway terms.
            read_floats(scene + 3384u, out + 144, 4u);
        }
    }

    const uint32_t sun_slot = read32(owner + 8u);
    const uint32_t twins = read32(refii::guest::Address(0x8349F7ACu));
    if (plausible(twins) && sun_slot < 65536u) {
        const uint32_t sun = read32(twins + sun_slot * 4u);
        if (plausible(sun)) {
            read_floats(sun + 208u, out + 132, 4u);
            read_floats(sun + 304u, out + 136, 4u);
            out[140] = static_cast<float>(GuestWordAt(base, sun + 336u) >> 24);
            read_floats(sun + 448u, out + 141, 2u);
        }
    }
    return kFloats;
}

/// THE WHOLE THEME BLOCK and the sky object's sun and moon, for the classic sky. Out, floats:
///   [0 .. 775]  the scene's theme block, 194 parameters x 4 lanes (scene+16 + 16 x index, the
///               table `sub_83288CA0` fills; Engine_ClassicThemeParams names them)
///   [776..779]  sun colour (sky S+0), [780..783] sun direction (S+16)
///   [784..787]  moon direction (M+0), [788] moon phase (M+20, an integer 0..7)
/// S = sky+144, M = sky+208, the sky being the render twin named by owner+16 (vtable 0x820052C8,
/// slot 17 `sub_8228F038` draws dome, moon, stars and clouds). Returns the floats written, 0
/// when the scene is not up.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetClassicTheme(float* out, uint32_t capacity) {
    constexpr uint32_t kTheme = 194u * 4u;
    constexpr uint32_t kFloats = kTheme + 13u;
    if (out == nullptr || capacity < kFloats) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read_floats = [base](uint32_t at, float* to, uint32_t count) {
        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t bits = GuestWordAt(base, at + i * 4u);
            std::memcpy(to + i, &bits, sizeof(float));
        }
    };
    const uint32_t mode = read32(refii::guest::Address(0x83496AB8u));
    const uint32_t a = plausible(mode) ? read32(mode + 12u) : 0u;
    const uint32_t b = plausible(a) ? read32(a + 88u) : 0u;
    const uint32_t wg = plausible(b) ? read32(b + 4u) : 0u;
    const uint32_t owner = plausible(wg) ? read32(wg + 92u) : 0u;
    const uint32_t scene = ClassicThemeScene(base);
    if (!plausible(owner) || scene == 0u) {
        return 0;
    }
    for (uint32_t i = 0; i < kFloats; ++i) {
        out[i] = 0.0f;
    }
    read_floats(scene + 16u, out, kTheme);
    const uint32_t twins = read32(refii::guest::Address(0x8349F7ACu));
    const uint32_t sky_slot = read32(owner + 16u);
    const uint32_t sky = plausible(twins) && sky_slot < 65536u ? read32(twins + sky_slot * 4u) : 0u;
    if (plausible(sky) && read32(sky) == refii::guest::Address(0x820052C8u)) {
        read_floats(sky + 144u, out + kTheme, 4u);
        read_floats(sky + 160u, out + kTheme + 4u, 4u);
        read_floats(sky + 208u, out + kTheme + 8u, 4u);
        out[kTheme + 12u] = static_cast<float>(read32(sky + 228u));
    }
    return kFloats;
}

}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2ClassicScene(const uint8_t* base) {
    return base != nullptr ? ClassicThemeScene(base) : 0u;
}

void Fable2HaloSpan(const uint8_t* base, uint32_t* out_begin, uint32_t* out_end) {
    *out_begin = base != nullptr ? GuestWordAt(base, refii::guest::Address(0x834A4DA0u)) : 0u;
    *out_end = base != nullptr ? GuestWordAt(base, refii::guest::Address(0x834A4DA4u)) : 0u;
}

/// EVERY LIGHT OF THE RENDER SCENE, not only the manager's active list: the scene registry's
/// lights (scene+3412, nodes of 24 bytes at +24..+28 with flag 1 at +4, objects at +12..+16, as
/// `sub_821FF800` walks them; a light is an object whose vtable+8 is `sub_8221FAE0`), less type 11
/// and those with L+338 set — what the manager's gather tests further against ONE eye, the view the
/// guest draws (player one's). For split screen's second view the classic renderer gathers from
/// these by the same rules against player two's eye (Engine_ClassicLights).
/// 36 floats per light: [0..19] as RefiiHostGetClassicLights (sphere L+112, colour L+208,
/// intensity L+448 as player one's eye left it, direction, type, range, cone, range scale, flags,
/// zone, [17] 0, [18] the light's address), then [20..22] position L+288, [23] fade distance
/// L+328, [24] fade range L+332, [25] flicker brightness L+224, [26] the flicker walk L+444,
/// [27..29] AABB min L+80, [30..32] AABB max L+96. Returns the lights written.
uint32_t Fable2GetClassicSceneLights(float* out, uint32_t capacity) {
    constexpr uint32_t kStride = 36u;
    if (out == nullptr || capacity < kStride) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xE0000000u; };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read_float = [base](uint32_t at) {
        const uint32_t bits = GuestWordAt(base, at);
        float value;
        std::memcpy(&value, &bits, sizeof(value));
        return value;
    };

    const uint32_t mode = read32(refii::guest::Address(0x83496AB8u));
    const uint32_t a = plausible(mode) ? read32(mode + 12u) : 0u;
    const uint32_t b = plausible(a) ? read32(a + 88u) : 0u;
    const uint32_t wg = plausible(b) ? read32(b + 4u) : 0u;
    const uint32_t owner = plausible(wg) ? read32(wg + 92u) : 0u;
    const uint32_t scenes = read32(refii::guest::Address(0x8349F79Cu));
    if (!plausible(owner) || !plausible(scenes)) {
        return 0;
    }
    const uint32_t scene_index = read32(owner + 4u);
    const uint32_t scene = scene_index < 4096u ? read32(scenes + scene_index * 4u) : 0u;
    if (!plausible(scene)) {
        return 0;
    }
    const uint32_t registry = scene + 3412u;
    const uint32_t nodes_begin = read32(registry + 24u);
    const uint32_t nodes_end = read32(registry + 28u);
    if (!plausible(nodes_begin) || nodes_end < nodes_begin || (nodes_end - nodes_begin) % 24u != 0u ||
        (nodes_end - nodes_begin) / 24u > 64u) {
        return 0;
    }
    const uint32_t stamp = refii::guest::Address(0x8221FAE0u);
    const uint32_t max_lights = capacity / kStride;
    uint32_t written = 0;
    for (uint32_t node = nodes_begin; node < nodes_end && written < max_lights; node += 24u) {
        if ((read32(node + 4u) & 1u) == 0u) {
            continue;
        }
        const uint32_t objects = read32(node + 12u);
        const uint32_t objects_end = read32(node + 16u);
        if (!plausible(objects) || objects_end < objects || objects_end - objects > 4u * 4096u) {
            continue;
        }
        for (uint32_t at = objects; at < objects_end && written < max_lights; at += 4u) {
            const uint32_t light = read32(at);
            const uint32_t vtable = plausible(light) ? read32(light) : 0u;
            if (!plausible(vtable) || read32(vtable + 8u) != stamp || read32(light + 4u) == 11u ||
                GuestByteAt(base, light + 338u) != 0u) {
                continue;
            }
            float* o = out + written * kStride;
            o[0] = read_float(light + 112u);
            o[1] = read_float(light + 116u);
            o[2] = read_float(light + 120u);
            o[3] = read_float(light + 124u);
            o[4] = read_float(light + 208u);
            o[5] = read_float(light + 212u);
            o[6] = read_float(light + 216u);
            o[7] = read_float(light + 448u);
            o[8] = read_float(light + 304u);
            o[9] = read_float(light + 308u);
            o[10] = read_float(light + 312u);
            o[11] = static_cast<float>(read32(light + 4u));
            o[12] = read_float(light + 320u);
            o[13] = read_float(light + 324u);
            o[14] = read_float(light + 452u);
            const uint32_t flag_word = read32(light + 336u);
            uint32_t flags = 0;
            flags |= ((flag_word >> 24) & 0xFFu) != 0u ? 1u : 0u;
            flags |= ((flag_word >> 16) & 0xFFu) != 0u ? 2u : 0u;
            flags |= ((flag_word >> 8) & 0xFFu) != 0u ? 4u : 0u;
            flags |= (read32(light + 484u) >> 24) != 0u ? 8u : 0u;
            o[15] = static_cast<float>(flags);
            const uint32_t zone = read32(light + 416u);
            std::memcpy(o + 16, &zone, sizeof(zone));
            o[17] = 0.0f;
            std::memcpy(o + 18, &light, sizeof(light));
            o[19] = 0.0f;
            o[20] = read_float(light + 288u);
            o[21] = read_float(light + 292u);
            o[22] = read_float(light + 296u);
            o[23] = read_float(light + 328u);
            o[24] = read_float(light + 332u);
            o[25] = read_float(light + 224u);
            o[26] = read_float(light + 444u);
            for (uint32_t k = 0; k < 3u; ++k) {
                o[27 + k] = read_float(light + 80u + 4u * k);
                o[30 + k] = read_float(light + 96u + 4u * k);
            }
            for (uint32_t k = 33u; k < kStride; ++k) {
                o[k] = 0.0f;
            }
            ++written;
        }
    }
    return written;
}

}  // namespace refii::fable2::bridge
