// refii - Fable 2 host bridge entity property, equipment, and world indicator feeds.

#include "fable2_bridge_internal.h"

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace {

/// The most worn records one entity's statement is copied out by.
constexpr uint32_t kStatedWornMax = 256u;

}  // namespace

extern "C" {

#define REFII_WORN_DYE_WORDS 6u

/// One carried item INSTANCE's record hash and dye, as the guest's dye accessor answered it at the owner's
/// last inventory sample (core/payload_bridge_fable2.h refii_bridge_item_dye): writes REFII_WORN_DYE_WORDS
/// words (record_hash, flags [bit 0 slot 1 dyed, bit 1 slot 2 dyed, bit 2 the owner's open byte as its worn
/// records state it], colour1, brightness1, colour2, brightness2). Returns 1 when stated, 0 otherwise.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetItemDyeState(uint32_t item, uint32_t* out_words,
                                                        uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < REFII_WORN_DYE_WORDS) {
        return 0u;
    }
    uint32_t owner = 0u;
    if (refii_bridge_item_dye(item, out_words, &owner) == 0u) {
        return 0u;
    }
    uint32_t worn[REFII_WORN_RECORD_WORDS];
    if (refii_bridge_worn_records(owner, worn, 1u, nullptr) != 0u && worn[1] != 0u) {
        out_words[1] |= 4u;
    }
    return out_words[0] != 0u ? 1u : 0u;
}


/// O(1) tracked companion dog address from `HeroDerivedSnapshot()` without walking the minimap merchant list.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetCompanionEntity(void) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory == nullptr ? nullptr : memory->virtual_membase();
    if (base == nullptr) {
        return 0u;
    }
    const uint32_t dog = refii::vfs::HeroDerivedSnapshot().dog_entity;
    return (dog >= 0x10000u && dog < 0xE0000000u && (GuestByteAt(base, dog + 144u) & 0x40u) != 0u)
               ? dog
               : 0u;
}

/// THE PAUSE BOOK'S MINIMAP TOKENS, as the guest placed them this open (pause_tokens_stated.cpp): `out`
/// takes REFII_PAUSE_TOKEN_FLOATS floats {has hero, x, y, z, turn, has dog, x, y, z, extent} — guest
/// world points, the hero token's turn in radians, the screen's projection extent — and `dog_entity`
/// the dog to plot instead of the guest's (player two's own co-op dog on their pause; 0 otherwise).
/// Returns 1 once a pause has opened, else 0.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetPauseTokens(float* out, uint32_t capacity, uint32_t* dog_entity) {
    return refii_bridge_pause_tokens(out, capacity, dog_entity) != 0 ? 1u : 0u;
}

/// THE BYTES OF ONE BONE MASK NODE — one per LIVE skeleton bone, 0..255, the weight the
/// overlay applies to that bone (`sub_82B7E3F8` writes `int(w*255+0.5)`, the bool setter 255
/// or 0; `sub_822A57D0` divides by 255 into the pose buffer's row2.W). Node layout
/// (`sub_82761CE8`): +28 skeleton id, +36 begin, +40 end of the byte vector. Returns the byte
/// count written (0 for a node that is not a mask or whose vector is not readable) and, when
/// asked, the skeleton id the mask was built against.
/// WHAT ANY ENTITY WEARS, as the guest last dressed it: the worn records of its appearance-modifier
/// component (id 15) in the vector's order, stated where the part commit or the static-mesh draw
/// consumes the whole vector (Fable2/src/vfs/src/hooks/worn_records_stated.cpp). The hider those
/// calls feed (`sub_824C13A8`) merges each item's `ClustersCovered` — or the female / `...Open...`
/// variants — into the cluster set the draw-list builder skips; the host takes the hashes from here
/// and the cluster names from its own copy of the GDB. Writes 2 words per item: the GDB hash and a
/// flags word (bit 0 female, as the hider's gender test last stated it; bit 1 the component's open
/// byte +0x3D). Returns the item count; 0 before the entity has been dressed.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityWornItems(uint32_t entity, uint32_t* out_words,
                                                           uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < 2u) {
        return 0u;
    }
    uint32_t records[kStatedWornMax * REFII_WORN_RECORD_WORDS];
    uint32_t gender = 0u;
    const uint32_t items = refii_bridge_worn_records(
        entity, records, std::min(word_capacity / 2u, kStatedWornMax), &gender);
    for (uint32_t i = 0u; i < items; ++i) {
        const uint32_t* record = records + i * REFII_WORN_RECORD_WORDS;
        out_words[i * 2u] = record[0];
        out_words[i * 2u + 1u] = (gender == 1u ? 1u : 0u) | (record[1] != 0u ? 2u : 0u);
    }
    return items;
}

/// THE DYE ON EACH WORN ITEM, stated with the worn records (worn_records_stated.cpp): the item's
/// `CInventoryInstanceDataDyed` as the same draw pass composites it. Writes REFII_WORN_DYE_WORDS words
/// per worn item: record hash, flags (bit 0 slot 1 dyed, bit 1 slot 2 dyed, bit 2 component 15 +0x3D
/// open), colour 1, brightness 1 bits, colour 2, brightness 2 bits. Same order as
/// RefiiHostGetEntityWornItems. Returns the item count; 0 before the entity has been dressed.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityWornDyes(uint32_t entity, uint32_t* out_words,
                                                          uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < REFII_WORN_DYE_WORDS) {
        return 0u;
    }
    uint32_t records[kStatedWornMax * REFII_WORN_RECORD_WORDS];
    const uint32_t items = refii_bridge_worn_records(
        entity, records, std::min(word_capacity / REFII_WORN_DYE_WORDS, kStatedWornMax), nullptr);
    for (uint32_t i = 0u; i < items; ++i) {
        const uint32_t* record = records + i * REFII_WORN_RECORD_WORDS;
        uint32_t* out = out_words + i * REFII_WORN_DYE_WORDS;
        out[0] = record[0];
        out[1] = record[2] | (record[1] != 0u ? 4u : 0u);
        for (uint32_t w = 2u; w < REFII_WORN_DYE_WORDS; ++w) {
            out[w] = record[w + 1u];
        }
    }
    return items;
}

/// THE SCARS ON AN ENTITY, as the scar pass `sub_825B8420` last walked them (scars_stated.cpp): the
/// `CECMorph` (component 116) vector of 12-byte records the save names in `CECMorph_vf9` — +0 BodyArea
/// (a mask), +4 TextureMorphRecordID, +8 Permanent (byte). The pass draws each with the record's
/// `MorphTexture`/`ScarTextureSpec`/`ScarTextureBump` when +8 is set, the `...Fresh` ones when not.
/// Three words per scar: area, record, permanent (0/1). Returns the scar count; 0 before the pass has
/// run for the entity.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityScars(uint32_t entity, uint32_t* out_words,
                                                       uint32_t word_capacity) {
    if (out_words == nullptr || word_capacity < REFII_SCAR_WORDS) {
        return 0u;
    }
    return refii_bridge_stated_scars(entity, out_words, word_capacity / REFII_SCAR_WORDS);
}

/// AN ENTITY'S GENDER, as `CECGender` (component 12) states it to the hider `sub_824C13A8`: the enum
/// at +12 its test loads (`lwz r11,0xC(r10); cmpwi cr6,r11,1` at 0x824C152C, worn_records_stated.cpp),
/// 1 female, 2 male. Returns 0 before the hider has tested it for the entity.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityGender(uint32_t entity) {
    return refii_bridge_stated_gender(entity);
}

/// WHAT EACH BUILT PART HIDES. The composite builder (`sub_8220DE88`, 0x8220E828..E8C0)
/// hides, on every part, the union of the cluster sets of every OTHER part whose sort layer is
/// strictly greater — a coat over a shirt, never a coat over itself. Both live on the
/// GraphicAppearanceMorph component's built vector (id 17, +0x38..+0x3C, 24-byte records):
/// model hash +0, an MSVC `std::set<LHString>` at +4 (head +8, size +12; nodes left/parent/
/// right/value/colour/isnil, the value an LHString handle whose object holds chars +0 and
/// length +4), the `ClusterSortLayer` +16 and the body-part byte +20. The guest built the
/// sets from the GDB with the wearer's gender and open state already applied
/// (`sub_8217EDE0`), so the host takes them as stated rather than re-deriving them.
/// Writes one line per part into out_text: `hash layer body name;name;...` (hash hex,
/// layer signed decimal, body 0/1), newline-separated. Returns the part count.
/// THE LIGHTING ZONE an entity's geometry is drawn in: a light lights a draw only when either
/// zone is 0 or both are equal (`sub_82AB6360`, 0x82AB6428-0x82AB644C). A CECBuilding's own
/// static geometry is in the zone of its definition hash, `entity+0x1C & 0x7FFFFFFF`, when
/// `entity+0x90 & 0x40` (StaticMesh AddToScene `sub_822370A8`, 0x82237260-0x822372B4), else 1;
/// everything else is in its renderable's zone at `+0xD0`, as the setter `sub_822D8AA8` last stated
/// it by `LightZoneMode` (+0xCC): the building under it, the owner's building, 1, or 0 for all
/// (light_zone_stated.cpp). The building branch has no stating call and stays a read. Returns 1 (the
/// mesh constructor's zone, `sub_82AA2658` 0x82AA26D8) before the setter has run for the entity.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityLightZone(uint32_t entity) {
    auto* memory = SafeKernelMemory();
    uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 1u;
    }
    constexpr uint32_t kBuilding = 67u;
    if (((GuestWordAt(base, entity + 0x24u + (kBuilding / 32u) * 4u) >> (kBuilding % 32u)) & 1u) != 0u) {
        const uint32_t building = EntityComponent(base, entity, kBuilding);
        if (building != 0u && (GuestWordAt(base, building + 0x1Cu) & (0x200u | 0x002u)) != 0u) {
            return 1u;
        }
        return (GuestByteAt(base, entity + 0x90u) & 0x40u) != 0u
            ? GuestWordAt(base, entity + 0x1Cu) & 0x7FFFFFFFu
            : 1u;
    }
    uint32_t zone = 1u;
    refii_bridge_light_zone(entity, &zone);
    return zone;
}

/// THE ENTITY'S OWN LIGHTING ZONE, the renderable's `+0xD0` as its setter stated it
/// (light_zone_stated.cpp), with no CECBuilding override: what
/// a light hosted on the entity lights from. `CECGraphicAppearanceLight` builds its light
/// descriptors from the renderable's zone word (`sub_825C2108` 0x825C23A4: `*(a3 + 52)` of the
/// renderable's zone block) and re-sends it through `sub_825C2060`, forcing 0 only for its own
/// IgnoreZoning byte (+126, 0x825C2074) — never the static-mesh definition-hash zone that
/// RefiiHostGetEntityLightZone reports for a CECBuilding's own geometry. Returns 1 before the setter
/// has run for the entity; the IgnoreZoning answer stays with the light's record on the host side,
/// as for RefiiHostGetEntityLightZone.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityOwnLightZone(uint32_t entity) {
    uint32_t zone = 1u;
    refii_bridge_light_zone(entity, &zone);
    return zone;
}

/// THE STATED CLOTH DISTANCE. The renderable (component 3) holds its definition's
/// `MaxClothDistance` at +0x2C (TU1 `sub_82572438` @0x825724f4, disc `sub_825470E0` @0x8254719c).
/// The twin is built from the renderable's ten floats at +0x24: `addi r10, r30, 0x24`
/// (TU1 0x822372d4 in `sub_822370A8`, disc 0x82237314) into `sub_82A442E8`, whose loop
/// (0x82a44350) copies them to descriptor+0x3C; the animated gather copies the same ten
/// (0x82209938, `sub_82209480`). The twin's init (`sub_82AA2A68`) hands descriptor+0x3C to
/// vtable+0x60, `sub_82AA2B30` (disc `sub_82A985E8`), which stores block[1] at twin+0x124 and
/// block[2] at twin+0x128. The cloth gate `sub_821E34B0` (disc `sub_821E3070`) loads twin+0x128
/// The UIDs the guest considers DEAD — destroyed placements it will not respawn.
///
/// WHY THIS EXISTS. We draw the region's build-time copy of a placement and hide it while the
/// guest has a live entity for that record. Smash a barrel and the guest drops its entity, so
/// the copy comes back and stands where the smashed one was — a ghost. "No live entity" is not
/// "should be visible"; the missing term is the guest's own statement that the placement is
/// gone, and it keeps one.
///
/// `sub_82366088` inserts on every destroy. Verified in the disassembly, offsets measured from
/// the ENTITY and the ENTITY MANAGER respectively:
///
///   8236627c  ld   r11, 0x14(r31)   ; r31 = entity  -> the 64-bit UID, the map KEY
///   8236628c  lwz  r11, 0x84(r31)   ; LayerHash, the map VALUE
///   82366298  addi r4, r30, 0x94    ; r30 = EntityManager -> the map at +148
///
/// And the node layout from the save writer `sub_82367398`, which walks the same tree:
/// The COMPONENTS one entity carries, as {id, pointer} pairs.
///
/// Which components an entity carries is a live-memory fact, and no decompile answers it. A
/// character whose component 6 holds `*(comp6 + 0x20) == 0` has no model hash there and can
/// only be drawn through the parts list on `CECGraphicAppearanceMorph` (component id 17) —
/// see RefiiHostGetEntityMorphParts — so which of the two applies has to be measured first.
///
/// This reads no offset INSIDE any component, only the list, so it depends on no layout
/// beyond the walk itself.
///
/// The walk is the entity's own component vector at `entity+0x48`..`entity+0x4C`, 8-byte
/// `{id, pointer}` pairs — the same walk `RefiiHostGetEntities` falls back to when the
/// accelerator at `entity+0x8C` is not plausible.
///
/// Writes `count * 2` words: id then pointer. Returns the number of PAIRS written, which is
/// capped at `max_pairs`; 0 means the entity has no readable component list.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetEntityComponents(uint32_t entity, uint32_t* out_pairs,
                                      uint32_t max_pairs) {
    if (out_pairs == nullptr || max_pairs == 0u) {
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

    const uint32_t components = read32(entity + 0x48u);
    const uint32_t components_end = read32(entity + 0x4Cu);
    if (!plausible(components) || components_end <= components) {
        return 0u;
    }

    // Bounded against a torn read the same way the entity walk is: a component vector that
    // claims to be enormous is a bad pointer pair, not an entity with thousands of parts.
    const uint32_t span = components_end - components;
    if (span > 0x4000u) {
        return 0u;
    }

    uint32_t written = 0u;
    for (uint32_t at = components; at + 8u <= components_end && written < max_pairs;
         at += 8u) {
        out_pairs[written * 2u] = read32(at);
        out_pairs[(written * 2u) + 1u] = read32(at + 4u);
        ++written;
    }

    return written;
}

}  // extern "C"

namespace refii::fable2::bridge {

uint32_t Fable2FindComponent(const uint8_t* base, uint32_t entity, uint32_t component_id) {
    if (base == nullptr || entity < 0x10000u || entity >= 0xC0000000u) {
        return 0u;
    }
    return EntityComponent(base, entity, component_id);
}

}  // namespace refii::fable2::bridge
