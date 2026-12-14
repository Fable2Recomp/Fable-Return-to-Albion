// refii - Fable 3's entities, as the guest holds them: the live entity walk, each one's transform
// and model, its skeleton pose, and the heroes.
//
// Every offset is from the Fable 3 IDB, each against its own base:
//
//   Game      = the game of the world on screen, *0x83597030 (presented_world.h)
//   EM        = *(*(*(Game+0x1C)+4)+4)   the entity manager (GetHeroEntityFromGameWorld sub_821A8B50)
//   EM+4      the live list's head; each node {next, prev, entity} sits at entity+0xC, pushed at the
//             front by sub_823BB2C0 (`stw r11,4(r31)` 0x823BB340, count `+0xC` 0x823BB34C)
//   EM+0x80 / EM+0x88   the slots holding player one's / player two's hero (** each)
//   entity+0x18  64-bit unique id   +0x20 the .gdb record id   +0x54/+0x58 the component vector,
//                {u32 id, u32 component} pairs   +0x80 the placement   +0x94 flags, 0x40 = live
//   component 3 (the renderable, CECGraphicAppearance, ctor sub_826B0450, 320 bytes):
//             +0xA0 position, +0xB0 orientation quaternion — the PREVIOUS transform: the game tick's
//             first act (sub_821C58F8 0x821C5918 -> sub_821EDAB8, over EM+0x70..+0x74) latches the
//             placement's slots 0x50/0x54 there (sub_8221E068: `stvx128` at r31+160 and +176) and
//             zeroes the dirty word +0x94; the tick then moves the placement, and the high-frequency
//             pass draws `prev*(1-alpha) + live*alpha` with a slerp (sub_8221A110: `lvx128 v0,r31,r7`
//             r7=160 at 0x8221A1D8, sub_82206430 on +176 at 0x8221A238), alpha = (step % 2 + 1) / 2
//             (sub_821CB7B0 disc 0x821CBCE0..0x821CBE00);
//             +0xE9 the interpolation ENABLE (`lbz r29,0xE9(r3)` 0x8221A194: zero takes the live
//             transform), 1 from the ctor (0x826B0640); the other `stb ...,0xE9(r)` sites
//             (disc 0x82964718, 0x828A76EC) are on objects not tied to this component;
//             +0x50 tint, float RGBA (SetTintColour sub_826B2D68 -> sub_826B2C70, bytes/255, ctor 1s);
//             +0x78 scale (SetScale sub_826B2068), +0x7C alpha (SetAlpha sub_826B2130), +0x80 camera
//             alpha (SetCameraAlpha sub_826B2250), all 1.0 from the ctor; the draw gate is
//             `+0xE5 && +0x7C * +0x80 >= 1e-4 && +0x114 == 0` (0x8221A12C..disc 0x8221B0C4);
//             +0xE5 drawable (SetAsDrawable sub_826B13A8);
//             +0xD0 the targeting highlight, float RGBA: the per-frame driver sub_8219AFA8 ramps the
//             category colour in through sub_826B2F28 (bytes B,G,R,A x 1/255 -> lanes R,G,B,A, stored
//             at +208..+223, 0x826B3040..0x826B3044), +0xC0 strength, +0xC4 shininess, +0xC8 minimum
//             brightness (sub_826B31D8/F78/9008, from flt_832DF550..D4 = 10, 4, 1); the proxy packet
//             disc sub_82688690 forwards +0xD0's lanes (words 8..10) and +0xC0/+0xC4 (6, 7), never the
//             Lua SetHighlightColour bytes at +0x60. Off is the ctor's zero colour (disc dword_83559AD0).
//   the placement, entity+0x80: a component-2 class, read as its slot 0x50 (position) / 0x54
//             (orientation) getters read it — see kPlacements below.
//   component 6 (animated mesh) / 4 (static mesh): +0x18 the model's resource id (FNV-1 of the
//             backslashed path, sub_822D5DE8)
//   component 6: +0x1C the published pose holder — sub_821EF7E0 swaps a fresh block in FIRST
//             (0x821EF840 bl sub_82210EA0) and only then copies the pose into it (0x821EF87C
//             bl sub_8221E4E0, from comp+0x38) and applies the one-bone override (comp+0x44 index,
//             comp+0x48 transform, 0x821EF880..0x821EF8B4): block +0xC bone count, +0x10 bones,
//             48 bytes each (quaternion xyzw, translation at +0x10, scale at +0x20), model space
//             (sub_82D80EC8: root stamped identity, children through sub_82229B18, which reads and
//             writes +0x00/+0x10 only — scale is each bone's own), skeleton order;
//             +0xA8 the skeleton: +0x38..+0x3C bone records {u32 name hash, i32 parent}, +0x9C..+0xA0
//             the rest pose (local, same 48-byte bones)
//
// The guest's world is Z-up, forward +Y; the shell converts.

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

#include "anim_batch_cache.h"
#include "appearance_sublist.h"
#include "core/payload_bridge.h"
#include "entity_anim_helpers.h"
#include "entity_walk.h"
#include "core/stated_static_world.h"
#include "host_abi.h"
#include "host_core.h"
#include "presented_world.h"
#include "../../vfs/include/fable3_guest_build.h"

namespace {

/// Component 3's static-mesh word and zone (TU3 0x822638C4 `lwz r11,0xFC(r3)` / 0x822638D4 `lwz
/// r5,0x100(r3)`; disc +0xF0 / +0xF4, disc 0x82264FA4 / disc 0x82264FB4): TU3 grew the class by 0x10.
uint32_t RenderableStaticMesh() { return refii::guest::Pick(0xFCu, 0xF0u); }
uint32_t RenderableZone() { return refii::guest::Pick(0x100u, 0xF4u); }

namespace walk = refii::fable3::walk;

using refii::hostcore::GuestByteAt;
using refii::hostcore::GuestReader;
using refii::hostcore::GuestWordAt;
using refii::hostcore::ReadGuestWords;
using refii::hostcore::SafeKernelMemory;
using walk::kMaxListed;
using walk::kOne;

constexpr uint32_t kMorphComponent = 20u;
constexpr uint32_t kEyesComponent = 7u;
constexpr uint32_t kMorphPartBytes = 128u;
constexpr uint32_t kBoneBytes = 48u;
constexpr uint32_t kMaxBones = 512u;
constexpr uint32_t kMultipleMeshComponent = 5u;
constexpr uint32_t kMeshRecordBytes = 64u;
constexpr uint32_t kGenderComponent = 13u;
constexpr uint32_t kWornComponent = 18u;
constexpr uint32_t kWornBytes = 0x60u;
constexpr uint32_t kAttachmentName = 64u;
constexpr uint32_t kBuildingComponent = 79u;
constexpr uint32_t kCollectableComponent = 84u;
constexpr uint32_t kBoneMorphBytes = 32u;
constexpr uint32_t kBoneMorphWords = 7u;

bool Plausible(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

const uint8_t* GuestBase() {
    rex::memory::Memory* memory = SafeKernelMemory();
    return memory == nullptr ? nullptr : memory->virtual_membase();
}

uint32_t Word(const uint8_t* base, uint32_t address) {
    return Plausible(address) ? GuestWordAt(base, address) : 0u;
}

/// The entity manager of the world standing now (the game's, or the GUI world's), else 0.
uint32_t EntityManager(const uint8_t* base) {
    const uint32_t game = refii::fable3::PresentedGame(base);
    if (game == 0u || GuestByteAt(base, game + 0xBAu) == 0u) {
        return 0u;
    }

    const uint32_t em = Word(base, Word(base, Word(base, game + 0x1Cu) + 4u) + 4u);
    return Plausible(em) ? em : 0u;
}

/// Bulk-reads the entity's component pairs into `out_pairs` ({id, ptr}, max `max_pairs` pairs)
/// and returns the number of pairs copied.
uint32_t ReadComponentPairs(const uint8_t* base, uint32_t entity, uint32_t* out_pairs, uint32_t max_pairs) {
    const uint32_t first = Word(base, entity + 0x54u);
    const uint32_t last = Word(base, entity + 0x58u);
    if (!Plausible(first) || last <= first || last - first > 0x4000u) {
        return 0u;
    }
    const uint32_t avail = (last - first) / 8u;
    const uint32_t take = avail < max_pairs ? avail : max_pairs;
    if (take > 0u) {
        ReadGuestWords(GuestReader{base}, first, out_pairs, take * 2u);
    }
    return take;
}

uint32_t FindInComponentPairs(const uint32_t* pairs, uint32_t pair_count, uint32_t id) {
    for (uint32_t i = 0u; i < pair_count; ++i) {
        if (pairs[i * 2u] == id) {
            const uint32_t component = pairs[(i * 2u) + 1u];
            return Plausible(component) ? component : 0u;
        }
    }
    return 0u;
}

/// The entity's component `id`, or 0.
uint32_t Component(const uint8_t* base, uint32_t entity, uint32_t id) {
    uint32_t pairs[256];
    const uint32_t count = ReadComponentPairs(base, entity, pairs, 128u);
    return FindInComponentPairs(pairs, count, id);
}

bool Live(const uint8_t* base, uint32_t entity) {
    return (GuestByteAt(base, entity + 0x94u) & 0x40u) != 0u;
}

float Float(const uint8_t* base, uint32_t address) {
    const uint32_t bits = GuestWordAt(base, address);
    float value;
    std::memcpy(&value, &bits, sizeof(value));
    return value;
}

/// Component 5's records [begin, end), checked as a begin <= end <= capacity triple; false when
/// the entity has none or the vector is mid-write.
bool MeshRecords(const uint8_t* base, uint32_t entity, uint32_t* out_begin, uint32_t* out_end) {
    const uint32_t component = Plausible(entity) ? Component(base, entity, kMultipleMeshComponent) : 0u;
    if (component == 0u) {
        return false;
    }

    const uint32_t begin = Word(base, component + 0x10u);
    const uint32_t end = Word(base, component + 0x14u);
    const uint32_t capacity = Word(base, component + 0x18u);
    if (!Plausible(begin) || end <= begin || capacity < end || ((end - begin) % kMeshRecordBytes) != 0u ||
        ((capacity - begin) % kMeshRecordBytes) != 0u || (end - begin) > 0x10000u) {
        return false;
    }

    *out_begin = begin;
    *out_end = end;
    return true;
}

/// The presented game's world manager, *(*(*(*(Game+0x1C)+4)+0x10)+4) (level_feed.cpp), else 0.
uint32_t WorldManager(const uint8_t* base) {
    const uint32_t game = refii::fable3::PresentedGame(base);
    const uint32_t container = game == 0u ? 0u : Word(base, Word(base, game + 0x1Cu) + 4u);
    const uint32_t world = Word(base, Word(base, container + 0x10u) + 4u);
    return Plausible(world) ? world : 0u;
}

/// An MSVC std::list<u32> whose head pointer is at `list` and size at `list+4`: the hashes into
/// `out` (up to `capacity`, `out` may be null). Returns the count walked.
uint32_t LayerList(const uint8_t* base, uint32_t list, uint32_t* out, uint32_t capacity) {
    const uint32_t head = Word(base, list);
    const uint32_t size = GuestWordAt(base, list + 4u);
    if (!Plausible(head) || size > 4096u) {
        return 0u;
    }

    const GuestReader reader{base};
    uint32_t written = 0u;
    uint32_t node = GuestWordAt(base, head);
    for (uint32_t guard = 0; guard <= size + 8u && node != head && Plausible(node); ++guard) {
        uint32_t node_words[3] = {0u, 0u, 0u};
        ReadGuestWords(reader, node, node_words, 3u);
        if (out != nullptr && written < capacity) {
            out[written] = node_words[2];
        }

        ++written;
        node = node_words[0];
    }

    return written;
}

/// The hero in slot `slot` (0x80 player one, 0x88 player two), or 0.
uint32_t Hero(const uint8_t* base, uint32_t em, uint32_t slot) {
    const uint32_t entity = Word(base, Word(base, em + slot));
    return Plausible(entity) ? entity : 0u;
}

/// The animated mesh's skeleton and its published pose block; false without a rig.
bool Rig(const uint8_t* base, uint32_t entity, uint32_t* out_skeleton, uint32_t* out_block,
         uint32_t* out_bones) {
    const uint32_t mesh = Component(base, entity, 6u);
    if (mesh == 0u) {
        return false;
    }

    const uint32_t skeleton = Word(base, mesh + 0xA8u);
    const uint32_t block = Word(base, Word(base, mesh + 0x1Cu));
    if (!Plausible(skeleton) || !Plausible(block)) {
        return false;
    }

    const uint32_t count = GuestWordAt(base, block + 0xCu);
    const uint32_t records_first = Word(base, skeleton + 0x38u);
    const uint32_t records_last = Word(base, skeleton + 0x3Cu);
    if (count == 0u || count > kMaxBones || !Plausible(records_first) ||
        (records_last - records_first) / 8u != count) {
        return false;
    }

    *out_skeleton = skeleton;
    *out_block = block;
    *out_bones = count;
    return true;
}

/// `count` 48-byte bones at `from` into 12 floats each, and the skeleton's parents.
/// The parent of each of `count` bones: the second word of each {name hash, parent} record.
void CopyParents(const uint8_t* base, uint32_t skeleton, uint32_t count, int32_t* out_parents) {
    static thread_local uint32_t records[kMaxBones * 2u];
    ReadGuestWords(GuestReader{base}, Word(base, skeleton + 0x38u), records, count * 2u);
    for (uint32_t bone = 0; bone < count; ++bone) {
        out_parents[bone] = static_cast<int32_t>(records[(bone * 2u) + 1u]);
    }
}

void CopyBones(const uint8_t* base, uint32_t from, uint32_t skeleton, uint32_t count,
               float* out_transforms, int32_t* out_parents) {
    static thread_local uint32_t bones[kMaxBones * 12u];
    ReadGuestWords(GuestReader{base}, from, bones, count * (kBoneBytes / 4u));
    std::memcpy(out_transforms, bones, count * kBoneBytes);
    if (out_parents != nullptr) {
        CopyParents(base, skeleton, count, out_parents);
    }
}

/// The element a fresh block's bones are constructed with (sub_82D7F9E0, the stores at
/// 0x82D7FC30..0x82D7FC64): quaternion (0,0,0,1), translation 0, scale (1,1,1,1).
constexpr uint32_t kFreshBone[12] = {0u, 0u, 0u, kOne, 0u, 0u, 0u, 0u, kOne, kOne, kOne, kOne};

/// Whether the published block is still waiting for its copy. The copy is forward (sub_8221E4E0
/// advances its pointers), so a block caught before or during it ends in constructor bones; a
/// last bone the skeleton rests away from the origin cannot sit there exactly in a copied pose.
bool AwaitingCopy(const uint8_t* base, uint32_t skeleton, uint32_t count, const uint32_t* words) {
    if (count < 2u || std::memcmp(words + ((count - 1u) * 12u), kFreshBone, sizeof(kFreshBone)) != 0) {
        return false;
    }

    const uint32_t rest = Word(base, skeleton + 0x9Cu) + ((count - 1u) * kBoneBytes) + 0x10u;
    for (uint32_t lane = 0; lane < 3u; ++lane) {
        if ((Word(base, rest + (lane * 4u)) & 0x7FFFFFFFu) != 0u) {
            return true;
        }
    }

    return false;
}


}  // namespace

extern "C" {

/// What the entity wears, component 18's vector (+0x10 begin, +0x14 end, 0x60-byte elements):

/// The live pose: the block the guest last published, model space (2).
///
/// TORN IS POSSIBLE. The block is published before it is filled (see the header), so a read can
/// land on constructor bones or a copy in progress. Coherent = the holder still names the block
/// after two copies, the copies agree, and the block is not still awaiting its copy. A torn read
/// still fills the bones; the shell holds its last pose.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityPose(uint32_t entity, float* out_transforms, int32_t* out_parents,
                                                      uint32_t max_bones, uint32_t* out_space, uint32_t* out_torn) {
    if (out_space != nullptr) *out_space = 0u;
    if (out_torn != nullptr) *out_torn = 0u;
    const uint8_t* base = GuestBase();
    uint32_t skeleton = 0u, block = 0u, count = 0u;
    if (base == nullptr || out_transforms == nullptr || !Plausible(entity) ||
        !Rig(base, entity, &skeleton, &block, &count) || count > max_bones) {
        return 0u;
    }

    const uint32_t holder = Word(base, Component(base, entity, 6u) + 0x1Cu);
    static thread_local uint32_t first[kMaxBones * 12u];
    static thread_local uint32_t second[kMaxBones * 12u];
    const uint32_t words = count * 12u;
    bool coherent = false;
    for (int attempt = 0; attempt < 4 && !coherent; ++attempt) {
        const uint32_t published = Word(base, holder);
        const uint32_t bones = Word(base, published + 0x10u);
        if (!Plausible(published) || !Plausible(bones)) {
            return 0u;
        }

        ReadGuestWords(GuestReader{base}, bones, first, words);
        ReadGuestWords(GuestReader{base}, bones, second, words);
        coherent = Word(base, holder) == published && std::memcmp(first, second, words * 4u) == 0 &&
                   !AwaitingCopy(base, skeleton, count, first);
    }

    std::memcpy(out_transforms, first, words * 4u);
    if (out_parents != nullptr) {
        CopyParents(base, skeleton, count, out_parents);
    }

    if (out_space != nullptr) *out_space = 2u;
    if (out_torn != nullptr) *out_torn = coherent ? 0u : 1u;
    return count;
}

/// The skeleton's rest pose, local.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityRestPose(uint32_t entity, float* out_transforms, int32_t* out_parents,
                                                          uint32_t max_bones) {
    const uint8_t* base = GuestBase();
    uint32_t skeleton = 0u, block = 0u, count = 0u;
    if (base == nullptr || out_transforms == nullptr || !Plausible(entity) ||
        !Rig(base, entity, &skeleton, &block, &count) || count > max_bones) {
        return 0u;
    }

    const uint32_t first = Word(base, skeleton + 0x9Cu);
    const uint32_t last = Word(base, skeleton + 0xA0u);
    if (!Plausible(first) || last < first || (last - first) / kBoneBytes != count) {
        return 0u;
    }

    CopyBones(base, first, skeleton, count, out_transforms, out_parents);
    return count;
}

/// Bone names as the model states them: Fable 3 keeps only each name's hash (CRC-32, init 0, no
/// final xor, sub_82412818), so a bone is named "0x%08X", as Engine_MdlEngine47 names the mesh's.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityBoneNames(uint32_t entity, char* out_names, uint32_t stride,
                                                           uint32_t max_bones) {
    const uint8_t* base = GuestBase();
    uint32_t skeleton = 0u, block = 0u, count = 0u;
    if (base == nullptr || out_names == nullptr || stride < 11u || !Plausible(entity) ||
        !Rig(base, entity, &skeleton, &block, &count) || count > max_bones) {
        return 0u;
    }

    const uint32_t records = Word(base, skeleton + 0x38u);
    if (Plausible(records) && count > 0u) {
        static thread_local uint32_t bone_records[kMaxBones * 2u];
        ReadGuestWords(GuestReader{base}, records, bone_records, count * 2u);
        for (uint32_t bone = 0; bone < count; ++bone) {
            std::snprintf(out_names + (bone * stride), stride, "0x%08X", bone_records[bone * 2u]);
        }
    }

    return count;
}

/// The guest skeleton's parent indices ({u32 name_hash, i32 parent} at skeleton+0x38), clamped
/// cleanly to [-1, count - 1].
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityBoneParents(uint32_t entity, int32_t* out_parents,
                                                             uint32_t max_bones) {
    const uint8_t* base = GuestBase();
    uint32_t skeleton = 0u, block = 0u, count = 0u;
    if (base == nullptr || out_parents == nullptr || !Plausible(entity) ||
        !Rig(base, entity, &skeleton, &block, &count) || count > max_bones) {
        return 0u;
    }

    refii::fable3::anim::ReadAndClampBoneParents(GuestReader{base}, skeleton, count, out_parents);
    return count;
}

/// Batched sparse non-unit bone scales (+0x20 lane) for active F3 clip-driven rigs, replacing
/// full 12-24 KB RefiiHostGetEntityPose copies in Engine_ClipAnimator.TakeStatedPose.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPoseDeltas(
    const refii::hostcore::RefiiPoseDeltaRequest* requests,
    uint32_t request_count,
    refii::hostcore::RefiiPoseDeltaHeader* out_headers,
    refii::hostcore::RefiiSparseScale* out_scales,
    uint32_t scale_capacity,
    refii::hostcore::RefiiFacialQuat* /*out_facial_quats*/,
    uint32_t /*facial_capacity*/) {
    if (requests == nullptr || out_headers == nullptr || request_count == 0u) {
        return 0u;
    }

    const uint8_t* base = GuestBase();
    auto& cache = refii::hostcore::AnimBatchCache();
    static thread_local uint32_t first[kMaxBones * 12u];
    static thread_local refii::hostcore::RefiiSparseScale scratch_scales[kMaxBones];

    uint32_t scale_used = 0u;
    const auto batch_lock = cache.LockBatch();
    for (uint32_t i = 0u; i < request_count; ++i) {
        const uint32_t entity = requests[i].entity;
        const uint32_t req_flags = requests[i].request_flags;
        const bool want_scales = (req_flags & refii::hostcore::kRefiiPoseRequestSparseScales) != 0u;
        const bool force_refresh = (req_flags & refii::hostcore::kRefiiPoseRequestForceRefresh) != 0u;

        refii::hostcore::RefiiPoseDeltaHeader& hdr = out_headers[i];
        hdr = refii::hostcore::RefiiPoseDeltaHeader{};
        hdr.entity = entity;

        uint32_t skeleton = 0u, block = 0u, count = 0u;
        if (base == nullptr || !Plausible(entity) || !Rig(base, entity, &skeleton, &block, &count)) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }

        const uint32_t holder = Word(base, Component(base, entity, 6u) + 0x1Cu);
        if (!want_scales) {
            const uint32_t published = Word(base, holder);
            if (!force_refresh &&
                cache.IsPoseDeltaUnchangedUnlocked(entity, published, refii::hostcore::kRefiiFnv1aOffsetBasis, req_flags)) {
                hdr.status = refii::hostcore::kRefiiPoseDeltaStatusUnchanged;
            } else {
                cache.CommitPoseDeltaUnlocked(entity, published, refii::hostcore::kRefiiFnv1aOffsetBasis, req_flags);
            }
            continue;
        }

        const uint32_t initial_published = Word(base, holder);
        // Zero-copy short-circuit: when guest folding is skipped or unchanged, holder still
        // points to the previously hashed published block; exit before copying bones * 48 bytes.
        if (!force_refresh && Plausible(initial_published) &&
            cache.MatchesPoseDeltaBlockUnlocked(entity, initial_published, req_flags)) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusUnchanged;
            continue;
        }

        const uint32_t words = count * 12u;
        uint32_t published = 0u;
        bool coherent = false;
        for (int attempt = 0; attempt < 4 && !coherent; ++attempt) {
            published = Word(base, holder);
            const uint32_t bones = Word(base, published + 0x10u);
            if (!Plausible(published) || !Plausible(bones)) {
                published = 0u;
                break;
            }
            ReadGuestWords(GuestReader{base}, bones, first, words);
            coherent = Word(base, holder) == published && !AwaitingCopy(base, skeleton, count, first);
        }
        if (published == 0u) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusInvalidRig;
            continue;
        }

        uint64_t hash = refii::hostcore::kRefiiFnv1aOffsetBasis;
        const uint32_t sparse_total = refii::fable3::anim::ExtractSparseNonUnitScales(
            first, count, scratch_scales, kMaxBones, &hash);

        if (!force_refresh && cache.IsPoseDeltaUnchangedUnlocked(entity, published, hash, req_flags)) {
            hdr.status = refii::hostcore::kRefiiPoseDeltaStatusUnchanged;
            continue;
        }

        if (sparse_total > 0u) {
            if (out_scales != nullptr && sparse_total <= scale_capacity &&
                scale_used <= scale_capacity - sparse_total) {
                std::memcpy(out_scales + scale_used, scratch_scales,
                            sparse_total * sizeof(refii::hostcore::RefiiSparseScale));
                hdr.scale_offset = scale_used;
                hdr.scale_count = static_cast<uint16_t>(sparse_total);
                scale_used += sparse_total;
                if (coherent) {
                    cache.CommitPoseDeltaUnlocked(entity, published, hash, req_flags);
                }
            } else {
                hdr.status |= refii::hostcore::kRefiiPoseDeltaStatusScalesTruncated;
            }
        } else {
            hdr.scale_count = 0u;
            if (coherent) {
                cache.CommitPoseDeltaUnlocked(entity, published, hash, req_flags);
            }
        }
    }

    return request_count;
}

/// The {id, component} pairs of the entity's component vector (+0x54..+0x58), as Fable 2's.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityComponents(uint32_t entity, uint32_t* out_pairs, uint32_t max_pairs) {
    const uint8_t* base = GuestBase();
    if (base == nullptr || out_pairs == nullptr || max_pairs == 0u || !Plausible(entity)) {
        return 0u;
    }
    return ReadComponentPairs(base, entity, out_pairs, max_pairs);
}

/// The lighting zone of the entity's geometry: the renderable's (component 3) +0xF4, which
/// sub_822638B8 keeps by LightZoneMode at +0xF0. A CECBuilding (component 79) in mode 0 is in the
/// zone of its own record id, `entity+0x20 & 0x7FFFFFFF`, while live, else 1 (the static-mesh
/// override sub_829F3800, 0x829F3824..disc 0x829AD840). 0 when the entity's light ignores zoning.
/// 1 without a renderable.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityLightZone(uint32_t entity) {
    const uint8_t* base = GuestBase();
    if (base == nullptr || !Plausible(entity)) {
        return 1u;
    }

    uint32_t pairs[256];
    const uint32_t pair_count = ReadComponentPairs(base, entity, pairs, 128u);
    const uint32_t light = FindInComponentPairs(pairs, pair_count, 8u);
    if (light != 0u && GuestByteAt(base, light + 0x9Au) != 0u) {
        return 0u;
    }

    const uint32_t renderable = FindInComponentPairs(pairs, pair_count, 3u);
    if (renderable == 0u) {
        return 1u;
    }

    if (FindInComponentPairs(pairs, pair_count, kBuildingComponent) != 0u &&
        GuestWordAt(base, renderable + RenderableStaticMesh()) == 0u) {
        return Live(base, entity) ? GuestWordAt(base, entity + 0x20u) & 0x7FFFFFFFu : 1u;
    }

    return GuestWordAt(base, renderable + RenderableZone());
}

/// The entity's OWN zone, the renderable's +0xF4 without the static-mesh building override — what
/// a light placed on a CECBuilding entity lights from. 0 when its light ignores zoning, 1 without
/// a renderable.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityOwnLightZone(uint32_t entity) {
    const uint8_t* base = GuestBase();
    if (base == nullptr || !Plausible(entity)) {
        return 1u;
    }

    uint32_t pairs[256];
    const uint32_t pair_count = ReadComponentPairs(base, entity, pairs, 128u);
    const uint32_t light = FindInComponentPairs(pairs, pair_count, 8u);
    if (light != 0u && GuestByteAt(base, light + 0x9Au) != 0u) {
        return 0u;
    }

    const uint32_t renderable = FindInComponentPairs(pairs, pair_count, 3u);
    return renderable == 0u ? 1u : GuestWordAt(base, renderable + RenderableZone());
}

/// The FNV-1 hashes of the activated layers: the world manager's list at +0x40 (head) / +0x44
/// (size), nodes {next, prev, hash}. Returns the count, which may exceed `capacity`.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetActiveLayers(uint32_t* out, uint32_t capacity) {
    const uint8_t* base = GuestBase();
    const uint32_t world = base == nullptr ? 0u : WorldManager(base);
    return world == 0u ? 0u : LayerList(base, world + 0x40u, out, capacity);
}

/// The body's proportions: the record *(comp6+0xAC) holds a dense vector at +0x10..+0x14, one
/// 32-byte entry per skeleton bone (offset float4 +0, scale float4 +16). Bulk-copies all bone entries
/// via ReadGuestWords and writes [bone, offset xyz, scale xyz] for each bone that is not identity.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetBoneMorph(uint32_t entity, uint32_t* out_words, uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < kBoneMorphWords) {
        return 0u;
    }

    const uint8_t* base = GuestBase();
    const uint32_t mesh = base == nullptr || !Plausible(entity) ? 0u : Component(base, entity, 6u);
    const uint32_t record = mesh == 0u ? 0u : Word(base, mesh + 0xACu);
    const uint32_t skeleton = mesh == 0u ? 0u : Word(base, mesh + 0xA8u);
    if (!Plausible(record) || !Plausible(skeleton)) {
        return 0u;
    }

    const uint32_t first = Word(base, record + 0x10u);
    const uint32_t last = Word(base, record + 0x14u);
    const uint32_t bones = (Word(base, skeleton + 0x3Cu) - Word(base, skeleton + 0x38u)) / 8u;
    if (!Plausible(first) || last <= first || ((last - first) % kBoneMorphBytes) != 0u ||
        (last - first) / kBoneMorphBytes != bones || bones > kMaxBones) {
        return 0u;
    }

    return refii::fable3::anim::BulkScanBoneMorph(GuestReader{base}, first, bones, out_words, word_capacity);
}

/// Dirty-checked morph fingerprint combining hook-bumped morphGeneration, record/vector pointers,
/// and guest morph weights so unchanged stationary rigs skip C# GetBoneMorph P/Invokes.
REFII_HOST_ABI_EXPORT uint64_t RefiiHostGetEntityMorphState(uint32_t entity, uint32_t* out_height_bits) {
    if (out_height_bits != nullptr) {
        *out_height_bits = 0u;
    }
    const uint8_t* base = GuestBase();
    const uint32_t gen = refii_bridge_morph_generation(entity);
    const uint32_t mesh = base == nullptr || !Plausible(entity) ? 0u : Component(base, entity, 6u);
    const uint32_t record = mesh == 0u ? 0u : Word(base, mesh + 0xACu);
    if (!Plausible(record)) {
        return gen == 0u ? 0ULL : refii::hostcore::Fnv1aMixU32(refii::hostcore::kRefiiFnv1aOffsetBasis, gen);
    }

    const uint32_t first = Word(base, record + 0x10u);
    const uint32_t last = Word(base, record + 0x14u);
    const uint32_t skeleton = Word(base, mesh + 0xA8u);
    auto& morph_cache = refii::hostcore::AnimBatchCache();
    uint64_t cached_hash = 0ULL;
    if (morph_cache.TryGetMorphHash(entity, gen, record, first, last, 0u, &cached_hash)) {
        return cached_hash;
    }

    uint64_t hash = refii::hostcore::kRefiiFnv1aOffsetBasis;
    hash = refii::hostcore::Fnv1aMixU32(hash, gen);
    hash = refii::hostcore::Fnv1aMixU32(hash, record);
    hash = refii::hostcore::Fnv1aMixU32(hash, first);
    hash = refii::hostcore::Fnv1aMixU32(hash, last);

    if (Plausible(skeleton) && Plausible(first) && last > first &&
        ((last - first) % kBoneMorphBytes) == 0u) {
        const uint32_t bones = (Word(base, skeleton + 0x3Cu) - Word(base, skeleton + 0x38u)) / 8u;
        if (bones > 0u && bones <= kMaxBones && (last - first) / kBoneMorphBytes == bones) {
            static thread_local uint32_t scratch[kMaxBones * 8u];
            ReadGuestWords(GuestReader{base}, first, scratch, bones * 8u);
            hash = refii::hostcore::Fnv1aMixWords(hash, scratch, bones * 8u);
        }
    }
    const uint64_t result = hash == 0ULL ? 1ULL : hash;
    morph_cache.CommitMorphHash(entity, gen, record, first, last, 0u, result);
    return result;
}

/// What the entity wears, component 18's vector (+0x10 begin, +0x14 end, 0x60-byte elements):
/// item = *(element+0), its GDB record *(item+4). Words per item: [record, flags], flags bit 0
/// female (component 13 +0xC == 1); bit 1, Fable 2's open state, is never set. Returns the count.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityWornItems(uint32_t entity, uint32_t* out_words, uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < 2u) {
        return 0u;
    }

    const uint8_t* base = GuestBase();
    if (base == nullptr || !Plausible(entity)) {
        return 0u;
    }
    uint32_t pairs[256];
    const uint32_t pair_count = ReadComponentPairs(base, entity, pairs, 128u);
    const uint32_t worn = FindInComponentPairs(pairs, pair_count, kWornComponent);
    if (worn == 0u) {
        return 0u;
    }

    const uint32_t gender = FindInComponentPairs(pairs, pair_count, kGenderComponent);
    const uint32_t flags = gender != 0u && GuestWordAt(base, gender + 0xCu) == 1u ? 1u : 0u;
    const uint32_t begin = Word(base, worn + 0x10u);
    const uint32_t end = Word(base, worn + 0x14u);
    if (!Plausible(begin) || end <= begin || ((end - begin) % kWornBytes) != 0u || (end - begin) / kWornBytes > 256u) {
        return 0u;
    }

    uint32_t written = 0u;
    for (uint32_t at = begin; at < end && written + 2u <= word_capacity; at += kWornBytes) {
        const uint32_t item = Word(base, at);
        const uint32_t record = Plausible(item) ? GuestWordAt(base, item + 4u) : 0u;
        if (record == 0u) {
            continue;
        }

        out_words[written++] = record;
        out_words[written++] = flags;
    }

    if (GuestWordAt(base, worn + 0x10u) != begin || GuestWordAt(base, worn + 0x14u) != end) {
        return 0u;  // a push reallocated mid-walk
    }

    return written / 2u;
}

/// Player one's and player two's heroes.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCoopPlayerEntities(uint32_t* out_one, uint32_t* out_two) {
    const uint8_t* base = GuestBase();
    const uint32_t em = base == nullptr ? 0u : EntityManager(base);
    const uint32_t one = em == 0u ? 0u : Hero(base, em, 0x80u);
    const uint32_t two = em == 0u ? 0u : Hero(base, em, 0x88u);
    if (out_one != nullptr) *out_one = one;
    if (out_two != nullptr) *out_two = two;
    return (one != 0u ? 1u : 0u) + (two != 0u ? 1u : 0u);
}

/// The local hero's entity, or 0: the shared shell's RefiiHostGetLocalHero, answered by the same
/// resolver RefiiHostGetHeroVitals uses.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetLocalHero(void) {
    const uint8_t* base = GuestBase();
    const uint32_t em = base == nullptr ? 0u : EntityManager(base);
    return em == 0u ? 0u : Hero(base, em, 0x80u);
}

/// The hero, which is what the shell asks this for; Fable 3's vitals are not stated yet, so the
/// words and values are left zero.
/// Player one's vitals in the shell's HeroVitals layout (HostBridge.GetHeroVitals), read from the
/// hero's components as Fable 3's own accessors read them. Component ids are the registrations'
/// (component_ids: CECStats 15, CECHealth 40, CECMoney 102):
///
///   words[0]   gold          CECMoney+0x0C   (vtable slot 0x38 disc sub_823AFCE0: `*(a1+12)`)
///   words[1]   renown        CECStats+0x44C  guild seals accumulated via renown (sub_823DA248
///                                            "GetTotalNumberOfGuildSealsAccumulatedViaRenown" less
///                                            the standing renown pool)
///   values[0]  health        CECHealth+0x14  (SetHeroHealth sub_8233D1B0 0x8233D31C deltas it;
///                                            sub_826279F0 clamps it at 0x82627BF4..0x82627C4C)
///   values[1]  base health   CECHealth+0x1C
///   values[2]  max health    sub_8227DB58: +0x1C + +0x20, capped at +0x24 while +0x50 is set
///   values[3]  morality      CECStats+0x368  ("GetMorality" sub_82226E48 `lfs 0x368`; the
///                                            accessor adds ability 11's modifier on top)
///   values[5]  morality min  CECStats+0x36C  ("GetMinMorality" sub_823D9350)
///   values[6]  morality max  CECStats+0x370  ("GetMaxMorality" sub_823D9348)
///   values[12] seals         CECStats+0x444 + +0x448   ("GetNumberOfGuildSeals" sub_823DA230)
///   values[13] renown seals  CECStats+0x444  ("GetNumberOfGuildSealsRenown" sub_823DA240)
///   values[14] pure seals    CECStats+0x448  ("ModifyGuildSeals" sub_823DA258 adds here)
///   values[16] seals earned  CECStats+0x444 + +0x44C
///
/// Fable 3 has no purity, no strength/skill/will pools and no ability levels; those lanes stay 0.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetHeroVitals(uint32_t* words, uint32_t word_capacity, float* values,
                                                      uint32_t value_capacity) {
    if (words != nullptr) std::memset(words, 0, word_capacity * sizeof(uint32_t));
    if (values != nullptr) std::memset(values, 0, value_capacity * sizeof(float));
    const uint8_t* base = GuestBase();
    const uint32_t em = base == nullptr ? 0u : EntityManager(base);
    const uint32_t hero = em == 0u ? 0u : Hero(base, em, 0x80u);
    if (hero == 0u || (words == nullptr && values == nullptr)) {
        return hero;
    }

    const auto word = [&](uint32_t index, uint32_t value) {
        if (words != nullptr && index < word_capacity) words[index] = value;
    };
    const auto real = [&](uint32_t index, float value) {
        if (values != nullptr && index < value_capacity) values[index] = value;
    };

    uint32_t pairs[256];
    const uint32_t pair_count = ReadComponentPairs(base, hero, pairs, 128u);

    if (const uint32_t money = FindInComponentPairs(pairs, pair_count, 102u)) {
        word(0, GuestWordAt(base, money + 0x0Cu));
    }

    if (const uint32_t health = FindInComponentPairs(pairs, pair_count, 40u)) {
        const float base_health = Float(base, health + 0x1Cu);
        float max_health = base_health + Float(base, health + 0x20u);
        if (GuestByteAt(base, health + 0x50u) != 0u) {
            const float cap = Float(base, health + 0x24u);
            max_health = max_health < 0.0f ? 0.0f : (max_health > cap ? cap : max_health);
        }

        real(0, Float(base, health + 0x14u));
        real(1, base_health);
        real(2, max_health);
    }

    if (const uint32_t stats = FindInComponentPairs(pairs, pair_count, 15u)) {
        uint32_t morals[3];
        ReadGuestWords(GuestReader{base}, stats + 0x368u, morals, 3u);
        float mf[3];
        std::memcpy(mf, morals, sizeof(mf));
        uint32_t seals[3];
        ReadGuestWords(GuestReader{base}, stats + 0x444u, seals, 3u);
        const uint32_t renown_seals = seals[0];
        const uint32_t pure_seals = seals[1];
        const uint32_t via_renown = seals[2];
        word(1, via_renown);
        real(3, mf[0]);
        real(5, mf[1]);
        real(6, mf[2]);
        real(12, static_cast<float>(renown_seals + pure_seals));
        real(13, static_cast<float>(renown_seals));
        real(14, static_cast<float>(pure_seals));
        real(16, static_cast<float>(renown_seals + via_renown));
    }

    return hero;
}

}  // extern "C"

namespace refii::fable3::bridge {

uint32_t Fable3FindComponent(const uint8_t* base, uint32_t entity, uint32_t component_id) {
    return (base != nullptr && Plausible(entity)) ? Component(base, entity, component_id) : 0u;
}

uint64_t Fable3SkeletonKey(const uint8_t* base, uint32_t entity) {
    uint32_t skeleton = 0u, block = 0u, count = 0u;
    if (base == nullptr || !Plausible(entity) || !Rig(base, entity, &skeleton, &block, &count)) {
        return 0u;
    }
    return (static_cast<uint64_t>(skeleton) << 32) | count;
}

}  // namespace refii::fable3::bridge
