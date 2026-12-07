// refii - Fable 2 host bridge Classic renderer particle, trail, weather, mist, and shadow sphere feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace refii::fable2::bridge {

/// The render scene's PARTICLE GROUPS as their render-side twins hold them: the data the sim
/// states to the renderer through the twin's receivers (`sub_821D8EA8` the records, material
/// and bounds; `sub_821D9D40` the transform), which the title's point-sprite draw
/// (`sub_821CA790`) turns into FACE_ME quads. Walks the scene's typed object list (O+3412) for
/// the two particle classes (types 12 and 30, `sub_82A43EA0` / `sub_82A449A8`) and writes, per
/// group whose +240 kind is 1 (quads; trails are 2 and 3):
///   a 320-float header, then count x 12 floats of 48-byte records as the stream holds them.
/// Header (R = the render object, D = *(*(R+180)+4) its render data, M = *(D+48) its material):
///   [0] R (bits) [1] R+240 kind [2] count R+176 [3] R+244
///   [4..6] bounds min R+80 [7] the owning particle-system instance (bits; 0 unknown,
///   ParticleTwinOwners) [8..10] bounds max R+96
///   [12..16] fade distances R+384..400 (in near, in far, out near, out far, alpha)
///   [17] scale R+404 [18] R+408 [19] R+409 [20] R+412
///   [21..36] the current transform R+320, row-major as the title lerps it (`sub_8288F408`)
///   [37] M (bits) [38] texture count M+180 [39..41] blend src/dst/op M+36..44 (engine enums:
///       0 ZERO 1 ONE 2 SRCCOLOR 3 INVSRCCOLOR 4 SRCALPHA 5 INVSRCALPHA 6 DESTCOLOR
///       7 INVDESTCOLOR 8 DESTALPHA 9 INVDESTALPHA; ops 0 ADD 1 SUB 2 REVSUB 3 MIN 4 MAX)
///   [42] soft fade distance M+48 [43] M+52 displacement [44] M+53 alpha ref 16 [45] M+56 fixed axes
///   [46..49] D+32 the fixed-axis quaternion [50] keyframe count (at most 19)
///   [51..53] the lighting object's +496 (the ambient the lit particle adds) [54] probe count
///   [64..253] 19 keyframes x 10: colour(4) size x, size y, global scale x, y, self-illum, start
///       (M+8 vector, stride 40: +0 colour, +16/+20 sizes, +24/+28 global scales, +32, +36)
///   [254..333] 4 textures x 20: key word, start time, x divisions, y divisions, 16 words of the
///       key's text when the key is a pointer to one (M+80 + 24 i: +4 key, +8 start, +20/+21);
///       the draw takes up to four (`sub_821CA790`, blend index clamp(M+180 - 1, 0, 3))
/// out[0] = groups written, out[1] = floats used; returns the floats used, 0 when the scene is
/// not up.
uint32_t Fable2GetClassicParticles(float* out, uint32_t capacity) {
    constexpr uint32_t kHeader = 340u;
    constexpr uint32_t kRecord = 12u;
    constexpr uint32_t kMaxRecords = 8192u;
    if (out == nullptr || capacity < 2u + kHeader) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    const auto plausible = [](uint32_t pointer) {
        return pointer >= 0x10000u && pointer < 0xC0000000u;
    };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read8 = [&read32](uint32_t at) {
        return (read32(at & ~3u) >> (8u * (3u - (at & 3u)))) & 0xFFu;
    };
    const auto read_floats = [base](uint32_t at, float* to, uint32_t count) {
        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t bits = GuestWordAt(base, at + i * 4u);
            std::memcpy(to + i, &bits, sizeof(float));
        }
    };
    const auto put_bits = [](float* to, uint32_t bits) { std::memcpy(to, &bits, sizeof(float)); };

    const uint32_t mode = read32(refii::guest::Address(0x83496AB8u));
    if (!plausible(mode)) {
        return 0;
    }
    const uint32_t a = read32(mode + 12u);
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
    const uint32_t list = scene + 3412u;
    const uint32_t nodes_begin = read32(list + 4u);
    const uint32_t nodes_end = read32(list + 8u);
    if (!plausible(nodes_begin) || nodes_end < nodes_begin || nodes_end - nodes_begin > 48u * 24u) {
        return 0;
    }
    const uint32_t lighting = read32(refii::guest::Address(0x834A4D60u));
    // The probe container the lit particle's ambient asks (`sub_821907F8`): *(scene+3408), read
    // at 0x821CA98C..A0 as *(*(view+4)+20)+0xD50. Its +72/+76 vector holds 12-byte entries.
    const uint32_t container = read32(scene + 3408u);
    const uint32_t probes = plausible(container)
        ? (read32(container + 76u) - read32(container + 72u)) / 12u
        : 0u;

    uint32_t used = 2u;
    const auto& owners = CachedParticleTwinOwners(base);
    uint32_t groups = 0u;
    for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
        const uint32_t type = read32(node);
        if (type != 12u && type != 30u) {
            continue;
        }
        const uint32_t objects_begin = read32(node + 12u);
        const uint32_t objects_end = read32(node + 16u);
        if (!plausible(objects_begin) || objects_end < objects_begin) {
            continue;
        }
        const uint32_t count_objects = (objects_end - objects_begin) / 4u;
        for (uint32_t i = 0; i < count_objects; ++i) {
            const uint32_t r = read32(objects_begin + i * 4u);
            if (!plausible(r) || read32(r + 240u) != 1u) {
                continue;
            }
            uint32_t count = read32(r + 176u);
            if (count == 0u || count > kMaxRecords) {
                continue;
            }
            const uint32_t shared = read32(r + 180u);
            const uint32_t data = plausible(shared) ? read32(shared + 4u) : 0u;
            if (!plausible(data)) {
                continue;
            }
            const uint32_t records = read32(data + 8u);
            const uint32_t material = read32(data + 48u);
            if (!plausible(records) || !plausible(material)) {
                continue;
            }
            if (used + kHeader + count * kRecord > capacity) {
                break;
            }
            float* h = out + used;
            for (uint32_t k = 0; k < kHeader; ++k) {
                h[k] = 0.0f;
            }
            put_bits(h + 0, r);
            { const auto owner = owners.find(r); put_bits(h + 7, owner != owners.end() ? owner->second : 0u); }
            h[1] = 1.0f;
            h[2] = static_cast<float>(count);
            h[3] = static_cast<float>(static_cast<int32_t>(read32(r + 244u)));
            read_floats(r + 80u, h + 4, 3u);
            read_floats(r + 96u, h + 8, 3u);
            read_floats(r + 384u, h + 12, 5u);
            read_floats(r + 404u, h + 17, 1u);
            h[18] = static_cast<float>(read8(r + 408u));
            h[19] = static_cast<float>(read8(r + 409u));
            read_floats(r + 412u, h + 20, 1u);
            read_floats(r + 320u, h + 21, 16u);
            put_bits(h + 37, material);
            const uint32_t textures = read32(material + 180u);
            h[38] = static_cast<float>(textures > 4u ? 4u : textures);
            h[39] = static_cast<float>(read32(material + 36u));
            h[40] = static_cast<float>(read32(material + 40u));
            h[41] = static_cast<float>(read32(material + 44u));
            read_floats(material + 48u, h + 42, 1u);
            h[43] = static_cast<float>(read8(material + 52u));
            h[44] = static_cast<float>(read8(material + 53u));
            h[45] = static_cast<float>(read8(material + 56u));
            read_floats(data + 32u, h + 46, 4u);
            const uint32_t keys_begin = read32(material + 8u);
            const uint32_t keys_end = read32(material + 12u);
            uint32_t keys = plausible(keys_begin) && keys_end >= keys_begin ? (keys_end - keys_begin) / 40u : 0u;
            if (keys > 19u) {
                keys = 19u;
            }
            h[50] = static_cast<float>(keys);
            if (plausible(lighting)) {
                read_floats(lighting + 496u, h + 51, 3u);
            }
            h[54] = static_cast<float>(probes);
            for (uint32_t k = 0; k < keys; ++k) {
                const uint32_t key = keys_begin + k * 40u;
                float* o = h + 64 + k * 10;
                read_floats(key, o, 4u);
                read_floats(key + 16u, o + 4, 2u);
                read_floats(key + 24u, o + 6, 2u);
                read_floats(key + 32u, o + 8, 2u);
            }
            for (uint32_t t = 0; t < textures && t < 4u; ++t) {
                const uint32_t entry = material + 80u + t * 24u;
                float* o = h + 254 + t * 20;
                const uint32_t key = read32(entry + 4u);
                put_bits(o, key);
                read_floats(entry + 8u, o + 1, 1u);
                o[2] = static_cast<float>(static_cast<int8_t>(read8(entry + 20u)));
                o[3] = static_cast<float>(static_cast<int8_t>(read8(entry + 21u)));
                // A key that points at printable text is the texture's path; carry it.
                if (plausible(key)) {
                    bool text = true;
                    for (uint32_t c = 0; c < 4u && text; ++c) {
                        const uint32_t ch = read8(key + c);
                        text = ch >= 0x20u && ch < 0x7Fu;
                    }
                    if (text) {
                        for (uint32_t w = 0; w < 16u; ++w) {
                            put_bits(o + 4 + w, read32(key + w * 4u));
                        }
                    }
                }
            }
            read_floats(records, h + kHeader, count * kRecord);
            used += kHeader + count * kRecord;
            ++groups;
        }
    }
    out[0] = static_cast<float>(groups);
    out[1] = static_cast<float>(used);
    return groups == 0u ? 0u : used;
}

/// The render scene's TRAILS (R+240 == 2) and DOUBLE TRAILS (3), as their render twins hold them,
/// for the title's TRAILS / DOUBLE_TRAILS vertex shaders. The draw (`sub_821CA5E8` 0x821CA6A4)
/// takes D = *(*(R+0xB4)+4) and the material TM = *(D+0x40) (trails) or DM = *(D+0x2C) (double),
/// drawing into the displacement target instead when TM+0x34 / DM+0x28 (IsDisplacementTexture) is
/// set (`Render_EffectStripDraw` 0x82A597B0 / `Render_EffectStripDraw2` 0x82A5A818: VS 0041 / 0043,
/// PS 0037, the renderer's ONE / ONE; header [55]).
/// The stream it draws is the ring at D (+8 base, +20 head, +32 mask, +36 count c) unrolled with
/// a point either side, as `sub_82179C00` / `sub_82A592F0` fill it: c + 3 points of 8 floats.
/// Per group a 288-float header, then the points:
///   [0] R (bits) [1] kind [2] n = R+176 [3] c [4] s (TM+0x20 / DM+0x14, int) [5] vertices
///   2((n-1)s+1) [6] closed loop (kind 2) [7] TM or DM (bits) [8..11] c366 (s, 1/((n-1)s), 1/s, 0)
///   [12..16] fades R+384..400 [17..32] transform R+320 [33] fixed axis TM+0x38 [34..37] D+48
///   quaternion [38] the owning particle-system instance (bits; 0 unknown, ParticleTwinOwners)
///   [42..44] blend src/dst/op (B+0/4/8; B = TM+0x24 / DM+0x18) [45] soft distance B+12
///   [46] B+16 [47] B+17 (alpha ref 16) [48] texture count [50] keyframes (<= 19)
///   [51..53] the lighting object's +496 [54] probe count
///   [56..207] 19 keyframes x 8: K+0..12 colour, K+16, K+20, K+24, 0 (TM/DM+8, stride 28)
///   [208..287] 4 textures x 20 as the quad export's [254..333] (block TM+0x50 / DM+0x2C)
/// out[0] = groups, out[1] = floats used; returns the floats used, 0 when none.
uint32_t Fable2GetClassicTrails(float* out, uint32_t capacity) {
    constexpr uint32_t kHeader = 288u;
    constexpr uint32_t kPoint = 8u;
    constexpr uint32_t kMaxPoints = 4096u;
    if (out == nullptr || capacity < 2u + kHeader) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; };
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read8 = [&read32](uint32_t at) {
        return (read32(at & ~3u) >> (8u * (3u - (at & 3u)))) & 0xFFu;
    };
    const auto read_floats = [base](uint32_t at, float* to, uint32_t count) {
        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t bits = GuestWordAt(base, at + i * 4u);
            std::memcpy(to + i, &bits, sizeof(float));
        }
    };
    const auto put_bits = [](float* to, uint32_t bits) { std::memcpy(to, &bits, sizeof(float)); };

    const uint32_t scene = ClassicThemeScene(base);
    if (scene == 0u) {
        return 0;
    }
    const uint32_t list = scene + 3412u;
    const uint32_t nodes_begin = read32(list + 4u);
    const uint32_t nodes_end = read32(list + 8u);
    if (!plausible(nodes_begin) || nodes_end < nodes_begin || nodes_end - nodes_begin > 48u * 24u) {
        return 0;
    }
    const uint32_t lighting = read32(refii::guest::Address(0x834A4D60u));
    const uint32_t container = read32(scene + 3408u);
    const uint32_t probes = plausible(container)
        ? (read32(container + 76u) - read32(container + 72u)) / 12u
        : 0u;

    uint32_t used = 2u;
    const auto& owners = CachedParticleTwinOwners(base);
    uint32_t groups = 0u;
    for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
        const uint32_t type = read32(node);
        if (type != 12u && type != 30u) {
            continue;
        }
        const uint32_t objects_begin = read32(node + 12u);
        const uint32_t objects_end = read32(node + 16u);
        if (!plausible(objects_begin) || objects_end < objects_begin) {
            continue;
        }
        for (uint32_t at = objects_begin; at + 4u <= objects_end; at += 4u) {
            const uint32_t r = read32(at);
            if (!plausible(r)) {
                continue;
            }
            const uint32_t kind = read32(r + 240u);
            if (kind != 2u && kind != 3u) {
                continue;
            }
            const uint32_t shared = read32(r + 180u);
            const uint32_t d = plausible(shared) ? read32(shared + 4u) : 0u;
            if (!plausible(d)) {
                continue;
            }
            const uint32_t m = read32(d + (kind == 2u ? 0x40u : 0x2Cu));
            if (!plausible(m)) {
                continue;
            }
            // IsDisplacementTexture (the key's +0x34 / +0x28): drawn into the displacement target.
            const bool displaces = read8(m + (kind == 2u ? 0x34u : 0x28u)) != 0u;
            const uint32_t n = read32(r + 176u);
            const uint32_t c = read32(d + 36u);
            if (n < 2u || c < n || c > kMaxPoints) {
                continue;  // `sub_82179C00`'s own exit
            }
            const uint32_t points = c + 3u;
            if (used + kHeader + points * kPoint > capacity) {
                break;
            }
            const int32_t sub = static_cast<int32_t>(read32(m + (kind == 2u ? 0x20u : 0x14u)));
            if (sub <= 0) {
                continue;
            }

            float* h = out + used;
            for (uint32_t k = 0; k < kHeader; ++k) {
                h[k] = 0.0f;
            }
            put_bits(h + 0, r);
            { const auto owner = owners.find(r); put_bits(h + 38, owner != owners.end() ? owner->second : 0u); }
            h[1] = static_cast<float>(kind);
            h[2] = static_cast<float>(n);
            h[3] = static_cast<float>(c);
            h[4] = static_cast<float>(sub);
            h[5] = static_cast<float>(2u * ((n - 1u) * static_cast<uint32_t>(sub) + 1u));
            put_bits(h + 7, m);
            h[55] = displaces ? 1.0f : 0.0f;
            const float span = static_cast<float>(n - 1u) * static_cast<float>(sub);
            h[8] = static_cast<float>(sub);
            h[9] = span > 0.0f ? 1.0f / span : 0.0f;
            h[10] = 1.0f / static_cast<float>(sub);
            read_floats(r + 384u, h + 12, 5u);
            read_floats(r + 320u, h + 17, 16u);
            if (kind == 2u) {
                h[33] = static_cast<float>(read8(m + 0x38u));
            }
            read_floats(d + 48u, h + 34, 4u);
            const uint32_t blend = m + (kind == 2u ? 0x24u : 0x18u);
            h[42] = static_cast<float>(read32(blend));
            h[43] = static_cast<float>(read32(blend + 4u));
            h[44] = static_cast<float>(read32(blend + 8u));
            read_floats(blend + 12u, h + 45, 1u);
            h[46] = static_cast<float>(read8(blend + 16u));
            h[47] = static_cast<float>(read8(blend + 17u));
            const uint32_t block = m + (kind == 2u ? 0x50u : 0x2Cu);
            const uint32_t textures = read32(block + 100u);
            h[48] = static_cast<float>(textures > 4u ? 4u : textures);
            const uint32_t keys_begin = read32(m + 8u);
            const uint32_t keys_end = read32(m + 12u);
            uint32_t keys = plausible(keys_begin) && keys_end >= keys_begin ? (keys_end - keys_begin) / 28u : 0u;
            if (keys > 19u) {
                keys = 19u;
            }
            h[50] = static_cast<float>(keys);
            if (plausible(lighting)) {
                read_floats(lighting + 496u, h + 51, 3u);
            }
            h[54] = static_cast<float>(probes);
            for (uint32_t k = 0; k < keys; ++k) {
                read_floats(keys_begin + k * 28u, h + 56 + k * 8, 7u);
            }
            for (uint32_t t = 0; t < textures && t < 4u; ++t) {
                const uint32_t entry = block + t * 24u;
                float* o = h + 208 + t * 20;
                const uint32_t key = read32(entry + 4u);
                put_bits(o, key);
                read_floats(entry + 8u, o + 1, 1u);
                o[2] = static_cast<float>(static_cast<int8_t>(read8(entry + 20u)));
                o[3] = static_cast<float>(static_cast<int8_t>(read8(entry + 21u)));
                if (plausible(key)) {
                    bool text = true;
                    for (uint32_t ch = 0; ch < 4u && text; ++ch) {
                        const uint32_t value = read8(key + ch);
                        text = value >= 0x20u && value < 0x7Fu;
                    }
                    if (text) {
                        for (uint32_t w = 0; w < 16u; ++w) {
                            put_bits(o + 4 + w, read32(key + w * 4u));
                        }
                    }
                }
            }

            // The stream: the ring unrolled from its head, with the points either side.
            const uint32_t ring = read32(d + 8u);
            const uint32_t head = read32(d + 20u);
            const uint32_t mask = read32(d + 32u);
            float* p = h + kHeader;
            const auto point = [&](uint32_t i, float* to) {
                read_floats(ring + ((head + i) & mask) * 32u, to, kPoint);
            };
            for (uint32_t i = 0; i < c; ++i) {
                point(i, p + (1u + i) * kPoint);
            }
            const float* first = p + kPoint;
            const float* second = p + 2u * kPoint;
            const float* last = p + c * kPoint;
            const float* before_last = p + (c - 1u) * kPoint;
            float* pre = p;
            float* post1 = p + (c + 1u) * kPoint;
            float* post2 = p + (c + 2u) * kPoint;
            bool closed = false;
            if (kind == 2u && c > 2u) {
                closed = true;
                for (uint32_t i = 0; i < 3u && closed; ++i) {
                    closed = std::fabs(first[i] - last[i]) < 0.003f;
                }
            }
            if (closed) {
                // A closed loop wraps: the neighbours are the ring's own (0x82179CB0..D38).
                std::memcpy(pre, p + (c - 1u) * kPoint, kPoint * sizeof(float));
                std::memcpy(post1, second, kPoint * sizeof(float));
                std::memcpy(post2, p + 3u * kPoint, kPoint * sizeof(float));
            } else {
                // Extrapolated: a trail its first float4 (its second the end point's), a double
                // trail its first seven floats (its eighth the end point's).
                const uint32_t lanes = kind == 2u ? 4u : 7u;
                for (uint32_t i = 0; i < kPoint; ++i) {
                    if (i < lanes) {
                        pre[i] = 2.0f * first[i] - second[i];
                        post1[i] = 2.0f * last[i] - before_last[i];
                        post2[i] = 3.0f * last[i] - 2.0f * before_last[i];
                    } else {
                        pre[i] = first[i];
                        post1[i] = last[i];
                        post2[i] = last[i];
                    }
                }
            }
            h[6] = closed ? 1.0f : 0.0f;
            used += kHeader + points * kPoint;
            ++groups;
        }
    }
    out[0] = static_cast<float>(groups);
    out[1] = static_cast<float>(used);
    return groups == 0u ? 0u : used;
}

/// What the title's RAIN (`0x822803D0`) and SNOW (`0x821BDE68`) draws read beyond the theme block
/// and the wind, which the frame export already carries. Out, floats:
///   [0] 1 when the light-zone stack (`0x834A4D68` begin, `0x834A4D6C` end) has a top zone Z
///       [1..3] its colour Z+0xD0 — the rain's diffuse and specular are 0.25 x it, the snow's
///       colour 0.75 + 0.25 x it (0x82281474, 0x821BEE20); without one, 0.1 and 1.
///   [4] the clock the snow animates by, `(float)dbl_83496E18` (0x821BEC30, binding 397)
///   [5] n, the scene's lights the rain may take: `*(scene+0xE64)`, a vector at +8 / +0xC of
///       32-byte entries whose light is at +0x10, kept when L+0xC0 == 1 (0x8228074C..0x822807B4).
///       The draw keeps those within 20 of the camera and drops the farthest down to three;
///       which camera is the host's, so the cut is the caller's.
///   [8..71] the snow's spell pushes, g_PushVector (binding 0x17A, 16 registers, 0x821BEC78): the
///       weather primitive's (scene list type 25, vtable 0x82004BC8) 8 slots at +0x50, each
///       (start xyz, clock + t1) and (end xyz, clock + t2), as message 24 states them
///       (`sub_82A77F60`, from the game's `sub_8260E100`: strikes, shots, spells)
///   [72..79] g_PushVectorOverDist (0x17B, 0x821BEC8C): 1 / d per slot at +0x150
///   [80 + 8i ..] position L+0x120 xyz, radius L+0x140, colour L+0xD0 rgb, 0.
/// Returns the floats written, 0 when the scene is not up.
uint32_t Fable2GetClassicWeather(float* out, uint32_t capacity) {
    constexpr uint32_t kHeader = 80u;
    constexpr uint32_t kLight = 8u;
    if (out == nullptr || capacity < kHeader) {
        return 0;
    }
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0;
    }
    const uint32_t scene = ClassicThemeScene(base);
    if (scene == 0u) {
        return 0;
    }
    const auto plausible = [](uint32_t pointer) { return pointer >= 0x10000u && pointer < 0xC0000000u; };
    const auto read_floats = [base](uint32_t at, float* to, uint32_t count) {
        for (uint32_t i = 0; i < count; ++i) {
            const uint32_t bits = GuestWordAt(base, at + i * 4u);
            std::memcpy(to + i, &bits, sizeof(float));
        }
    };
    for (uint32_t i = 0; i < kHeader; ++i) {
        out[i] = 0.0f;
    }

    const uint32_t zones_begin = GuestWordAt(base, refii::guest::Address(0x834A4D68u));
    const uint32_t zones_end = GuestWordAt(base, refii::guest::Address(0x834A4D6Cu));
    if (plausible(zones_end) && zones_end > zones_begin && zones_end - zones_begin < 0x10000u) {
        const uint32_t zone = GuestWordAt(base, zones_end - 4u);
        if (plausible(zone)) {
            out[0] = 1.0f;
            read_floats(zone + 0xD0u, out + 1, 3u);
        }
    }

    const uint32_t clock_at = refii::guest::Address(0x83496E18u);
    const uint64_t clock_bits = (static_cast<uint64_t>(GuestWordAt(base, clock_at)) << 32) |
        GuestWordAt(base, clock_at + 4u);
    double clock = 0.0;
    std::memcpy(&clock, &clock_bits, sizeof(clock));
    out[4] = std::isfinite(clock) ? static_cast<float>(clock) : 0.0f;

    // The snow's push slots: the weather primitive in the scene's typed list (type 25).
    for (uint32_t k = 0; k < 8u; ++k) {
        out[72u + k] = 0.0f;
    }
    {
        const uint32_t list = scene + 3412u;
        const uint32_t nodes_begin = GuestWordAt(base, list + 4u);
        const uint32_t nodes_end = GuestWordAt(base, list + 8u);
        if (plausible(nodes_begin) && nodes_end >= nodes_begin && nodes_end - nodes_begin <= 48u * 24u) {
            for (uint32_t node = nodes_begin; node + 24u <= nodes_end; node += 24u) {
                if (GuestWordAt(base, node) != 25u) {
                    continue;
                }
                const uint32_t objects_begin = GuestWordAt(base, node + 12u);
                const uint32_t objects_end = GuestWordAt(base, node + 16u);
                const uint32_t weather = plausible(objects_begin) && objects_end > objects_begin
                    ? GuestWordAt(base, objects_begin) : 0u;
                if (plausible(weather)) {
                    read_floats(weather + 0x50u, out + 8, 64u);
                    read_floats(weather + 0x150u, out + 72, 8u);
                }
                break;
            }
        }
    }

    uint32_t lights = 0u;
    const uint32_t list = GuestWordAt(base, scene + 0xE64u);
    if (plausible(list)) {
        const uint32_t begin = GuestWordAt(base, list + 8u);
        const uint32_t end = GuestWordAt(base, list + 0xCu);
        if (plausible(begin) && end >= begin && end - begin < 0x40000u) {
            for (uint32_t at = begin; at + 32u <= end; at += 32u) {
                if (kHeader + (lights + 1u) * kLight > capacity) {
                    break;
                }
                const uint32_t light = GuestWordAt(base, at + 0x10u);
                if (!plausible(light) || GuestWordAt(base, light + 0xC0u) != 1u) {
                    continue;
                }
                float* row = out + kHeader + lights * kLight;
                read_floats(light + 0x120u, row, 3u);
                read_floats(light + 0x140u, row + 3, 1u);
                read_floats(light + 0xD0u, row + 4, 3u);
                row[7] = 0.0f;
                ++lights;
            }
        }
    }
    out[5] = static_cast<float>(lights);
    return kHeader + lights * kLight;
}

}  // namespace refii::fable2::bridge
