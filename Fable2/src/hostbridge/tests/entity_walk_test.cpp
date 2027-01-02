// refii — Fable 2 header-only entity, placement, attachment, layer, dead-entity, and P4 step-end
// walk tests (`fable2_entity_walk.h`) on synthetic big-endian guest memory with page boundaries
// and unreadable pages. Exits non-zero on failure.

#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <unordered_map>
#include <unordered_set>

#include "core/fable2_entity_walk.h"
#include "core/stated_entities.h"
#include "core/stated_static_world.h"

namespace {

namespace walk = refii::fable2::walk;
using refii::hostcore::ForEachGuestPage;
using refii::hostcore::kGuestSpanPage;

struct SyntheticMemory {
  std::unordered_map<uint32_t, std::array<uint8_t, kGuestSpanPage>> pages;
  std::unordered_set<uint32_t> unreadable;

  bool Readable(uint32_t page) const { return pages.count(page) != 0 && unreadable.count(page) == 0; }

  uint8_t* At(uint32_t address) {
    auto& page = pages[address / kGuestSpanPage];
    return page.data() + (address % kGuestSpanPage);
  }

  void EnsureRange(uint32_t address, uint32_t bytes) {
    const uint32_t first = address / kGuestSpanPage;
    const uint32_t last = (address + bytes - 1u) / kGuestSpanPage;
    for (uint32_t p = first; p <= last; ++p) {
      pages[p];
    }
  }

  void Put8(uint32_t address, uint8_t value) { *At(address) = value; }

  void Put32(uint32_t address, uint32_t value) {
    for (int i = 0; i < 4; ++i) {
      Put8(address + i, static_cast<uint8_t>(value >> (24 - 8 * i)));
    }
  }

  void PutF(uint32_t address, float value) {
    uint32_t bits = 0u;
    std::memcpy(&bits, &value, sizeof(bits));
    Put32(address, bits);
  }

  void PutStringRep(uint32_t rep_addr, uint32_t chars_addr, const char* text) {
    const uint32_t len = static_cast<uint32_t>(std::strlen(text));
    EnsureRange(rep_addr, 8u);
    EnsureRange(chars_addr, len + 1u);
    Put32(rep_addr + 0u, chars_addr);
    Put32(rep_addr + 4u, len);
    for (uint32_t i = 0u; i <= len; ++i) {
      Put8(chars_addr + i, static_cast<uint8_t>(text[i]));
    }
  }

  void Guarded(uint32_t address, uint8_t* out, std::size_t size) const {
    if (size == 0u) {
      return;
    }
    const uint32_t first = address / kGuestSpanPage;
    const uint32_t last = static_cast<uint32_t>((address + size - 1u) / kGuestSpanPage);
    for (uint32_t page = first; page <= last; ++page) {
      if (!Readable(page)) {
        std::memset(out, 0, size);
        return;
      }
    }
    for (std::size_t done = 0u; done < size;) {
      const uint32_t at = address + static_cast<uint32_t>(done);
      const std::size_t room = kGuestSpanPage - (at % kGuestSpanPage);
      const std::size_t chunk = size - done < room ? size - done : room;
      std::memcpy(out + done, pages.at(at / kGuestSpanPage).data() + (at % kGuestSpanPage), chunk);
      done += chunk;
    }
  }

  void Copy(uint32_t address, void* out, std::size_t size) const {
    ForEachGuestPage(address, out, size,
                     [this](uint32_t at, uint8_t* into, std::size_t chunk) { Guarded(at, into, chunk); });
  }

  uint32_t Word(uint32_t address) const {
    uint8_t b[4];
    Guarded(address, b, 4u);
    return (uint32_t{b[0]} << 24) | (uint32_t{b[1]} << 16) | (uint32_t{b[2]} << 8) | b[3];
  }

  uint8_t Byte(uint32_t address) const {
    uint8_t b = 0u;
    Guarded(address, &b, 1u);
    return b;
  }
};

int g_failures = 0;

void Require(bool cond, const char* message) {
  if (!cond) {
    ++g_failures;
    std::fprintf(stderr, "FAIL: %s\n", message);
  }
}

bool Near(float a, float b, float eps = 1e-3f) { return std::fabs(a - b) <= eps; }

uint32_t AddComponent(SyntheticMemory& mem, uint32_t entity, uint32_t& pair_cursor, uint8_t id,
                      uint32_t comp_addr, bool set_accel = true) {
  const uint32_t word_off = 0x24u + ((id / 32u) * 4u);
  mem.Put32(entity + word_off, mem.Word(entity + word_off) | (1u << (id % 32u)));
  const uint32_t pairs_base = mem.Word(entity + 0x48u);
  const uint32_t slot = (pair_cursor - pairs_base) / 8u;
  mem.Put32(pair_cursor + 0u, id);
  mem.Put32(pair_cursor + 4u, comp_addr);
  pair_cursor += 8u;
  mem.Put32(entity + 0x4Cu, pair_cursor);
  if (set_accel) {
    const uint32_t accel = mem.Word(entity + 0x8Cu);
    if (walk::Plausible(accel)) {
      mem.Put8(accel + id, static_cast<uint8_t>(slot));
    }
  }
  return comp_addr;
}

uint32_t InitEntity(SyntheticMemory& mem, uint32_t entity, uint32_t pairs_addr, uint32_t accel_addr,
                    uint64_t uid, uint32_t record_hash, bool live = true) {
  mem.EnsureRange(entity, 0xA0u);
  mem.EnsureRange(pairs_addr, 256u);
  mem.EnsureRange(accel_addr, 256u);
  mem.Put32(entity + 0x14u, static_cast<uint32_t>(uid >> 32));
  mem.Put32(entity + 0x18u, static_cast<uint32_t>(uid));
  mem.Put32(entity + 0x1Cu, record_hash);
  mem.Put32(entity + 0x48u, pairs_addr);
  mem.Put32(entity + 0x4Cu, pairs_addr);
  mem.Put32(entity + 0x8Cu, accel_addr);
  mem.Put8(entity + 0x90u, live ? 0x40u : 0x00u);
  return pairs_addr;
}

void InitConstructedLook(SyntheticMemory& mem, uint32_t look) {
  mem.EnsureRange(look, 0xE0u);
  mem.PutF(look + 0x50u, 1.0f);
  mem.PutF(look + 0x54u, 1.0f);
  mem.PutF(look + 0x58u, 1.0f);
  mem.PutF(look + 0x5Cu, 1.0f);
  mem.PutF(look + 0x6Cu, 1.0f);
  mem.PutF(look + 0x70u, 1.0f);
  mem.PutF(look + 0x74u, 1.0f);
  mem.Put8(look + 0xC5u, 1u);
}

void TestLiveAndEntityComponentCrossPage() {
  SyntheticMemory mem;
  // Place entity straddling page 0x10000 and page 0x10001 boundary (0x10000FD0).
  const uint32_t entity = 0x10000FD0u;
  const uint32_t pairs = 0x10010000u;
  const uint32_t accel = 0x10011000u;
  uint32_t cursor = InitEntity(mem, entity, pairs, accel, 0xAABBCCDD11223344ull, 0x55667788u, true);

  AddComponent(mem, entity, cursor, 3u, 0x10020000u, /*set_accel=*/true);
  AddComponent(mem, entity, cursor, 67u, 0x10021000u, /*set_accel=*/false);

  const walk::EntityFields fields(mem, entity);
  Require(walk::Live(fields), "straddling live entity has live bit set");
  Require(walk::EntityComponent(mem, fields, entity, 3u) == 0x10020000u,
          "accelerator finds comp 3");
  Require(walk::EntityComponent(mem, fields, entity, 67u) == 0x10021000u,
          "linear fallback finds comp 67 > 64");
  Require(walk::EntityComponent(mem, fields, entity, 20u) == 0u,
          "absent component returns 0");

  // Unreadable page returns zeros cleanly.
  mem.unreadable.insert((entity + 0x90u) / kGuestSpanPage);
  const walk::EntityFields dead_fields(mem, entity);
  Require(!walk::Live(dead_fields), "unreadable live byte safely yields false");
}

void TestPlacementsAndDelegates() {
  SyntheticMemory mem;
  auto translate = [](uint32_t vtable) { return vtable; };

  uint32_t pos[3]{};
  uint32_t ori[4]{};
  uint32_t bad = 0u;

  // 1. Direct placement (0x82007258).
  const uint32_t p_direct = 0x10030000u;
  mem.EnsureRange(p_direct, 0x60u);
  mem.Put32(p_direct, 0x82007258u);
  mem.PutF(p_direct + 0x20u, 11.0f);
  mem.PutF(p_direct + 0x24u, 22.0f);
  mem.PutF(p_direct + 0x28u, 33.0f);
  mem.PutF(p_direct + 0x30u, 0.0f);
  mem.PutF(p_direct + 0x34u, 0.70710678f);
  mem.PutF(p_direct + 0x38u, 0.0f);
  mem.PutF(p_direct + 0x3Cu, 0.70710678f);
  Require(walk::LivePlacement(mem, p_direct, translate, pos, ori, &bad) && bad == 0u,
          "direct EC2 placement resolves");
  Require(Near(walk::FloatOf(pos[0]), 11.0f) && Near(walk::FloatOf(ori[1]), 0.7071f),
          "direct pos and ori match");

  // 2. Hybrid placement (0x82007038) with Havok phantom proxy (0x82005720).
  const uint32_t p_hybrid = 0x10031000u;
  const uint32_t body = 0x10031200u;
  const uint32_t proxy = 0x10031400u;
  const uint32_t phantom = 0x10031600u;
  mem.EnsureRange(p_hybrid, 0x100u);
  mem.EnsureRange(body, 0x60u);
  mem.EnsureRange(proxy, 0x60u);
  mem.EnsureRange(phantom, 0x100u);
  mem.Put32(p_hybrid, 0x82007038u);
  mem.Put32(p_hybrid + 0x20u, body);
  mem.Put8(p_hybrid + 0xA4u, 0u);
  mem.Put32(body + 0x38u, proxy);
  mem.Put32(proxy, 0x82005720u);
  mem.Put32(proxy + 0x2Cu, phantom);
  // Identity 3x4 basis (columns stored with stride 4 floats) + position (4, 5, 6) at +0xD0.
  mem.PutF(phantom + 0xA0u + 0u, 1.0f);
  mem.PutF(phantom + 0xA0u + 20u, 1.0f);
  mem.PutF(phantom + 0xA0u + 40u, 1.0f);
  mem.PutF(phantom + 0xD0u + 0u, 4.0f);
  mem.PutF(phantom + 0xD0u + 4u, 5.0f);
  mem.PutF(phantom + 0xD0u + 8u, 6.0f);
  Require(walk::LivePlacement(mem, p_hybrid, translate, pos, ori, &bad),
          "hybrid Havok phantom placement resolves");
  Require(Near(walk::FloatOf(pos[0]), 4.0f) && Near(walk::FloatOf(pos[2]), 6.0f) &&
              Near(walk::FloatOf(ori[3]), 1.0f),
          "phantom position and quaternion match");

  // 3. Chained delegate placement (0x820070F0 -> 0x82006A40 -> 0x82006B30).
  const uint32_t p_del = 0x10032000u;
  const uint32_t d0 = 0x10032200u;
  const uint32_t d1 = 0x10032400u;
  mem.EnsureRange(p_del, 0x60u);
  mem.EnsureRange(d0, 0x60u);
  mem.EnsureRange(d1, 0x80u);
  mem.Put32(p_del, 0x820070F0u);
  mem.Put32(p_del + 0x20u, d0);
  mem.Put32(d0, 0x82006A40u);
  mem.Put32(d0 + 0x38u, d1);
  mem.Put32(d1, 0x82006B30u);
  mem.PutF(d1 + 0x50u, 77.0f);
  mem.PutF(d1 + 0x54u, 88.0f);
  mem.PutF(d1 + 0x58u, 99.0f);
  mem.PutF(d1 + 0x6Cu, 1.0f);
  Require(walk::LivePlacement(mem, p_del, translate, pos, ori, &bad),
          "chained delegate EC2 placement resolves");
  Require(Near(walk::FloatOf(pos[0]), 77.0f) && Near(walk::FloatOf(pos[2]), 99.0f),
          "delegate chain position matches");

  // 4. Unknown vtable surfaces its address.
  const uint32_t p_bad = 0x10033000u;
  mem.EnsureRange(p_bad, 16u);
  mem.Put32(p_bad, 0x10ABCDEFu);
  Require(!walk::LivePlacement(mem, p_bad, translate, pos, ori, &bad) && bad == 0x10ABCDEFu,
          "unknown EC2 vtable is reported");
}

void TestModelAttachmentsLayersDeadAndPublishStep() {
  SyntheticMemory mem;
  auto translate = [](uint32_t vtable) { return vtable; };

  // Build world manager deactivated layers circular list (wm + 72 -> head + 4, size + 8).
  const uint32_t wm = 0x10040000u;
  const uint32_t l_head = 0x10040100u;
  const uint32_t l_node = 0x10040140u;
  mem.EnsureRange(wm, 0x80u);
  mem.EnsureRange(l_head, 16u);
  mem.EnsureRange(l_node, 16u);
  mem.Put32(wm + 76u, l_head);
  mem.Put32(wm + 80u, 1u);
  mem.Put32(l_head + 0u, l_node);
  mem.Put32(l_node + 0u, l_head);
  mem.Put32(l_node + 8u, 0xABCD0001u);

  // Build dead entities RB-tree (em + 152 -> head, em + 156 -> size).
  const uint32_t em = 0x10050000u;
  const uint32_t d_head = 0x10050100u;
  const uint32_t d_node = 0x10050140u;
  mem.EnsureRange(em, 0xC0u);
  mem.EnsureRange(d_head, 32u);
  mem.EnsureRange(d_node, 32u);
  mem.Put32(em + 152u, d_head);
  mem.Put32(em + 156u, 1u);
  mem.Put32(d_head + 4u, d_node);
  mem.Put8(d_node + 25u, 0u);
  mem.Put32(d_node + 12u, 0x11112222u);
  mem.Put32(d_node + 16u, 0x33334444u);

  // Static owned record entity + dynamic creature entity in EM doubly-linked list (em + 8).
  const uint32_t link_static = 0x10051000u;
  const uint32_t link_dyn = 0x10051040u;
  const uint32_t e_static = 0x10060000u;
  const uint32_t e_dyn = 0x10061000u;
  const uint32_t e_child = 0x10062000u;
  mem.EnsureRange(link_static, 16u);
  mem.EnsureRange(link_dyn, 16u);
  mem.Put32(em + 8u, link_static);
  mem.Put32(em + 0x10u, 2u);
  mem.Put32(link_static + 0u, link_dyn);
  mem.Put32(link_static + 8u, e_static);
  mem.Put32(link_dyn + 0u, 0u);
  mem.Put32(link_dyn + 8u, e_dyn);

  // Stationary owned `.save` entity (record 0xCAFE0001).
  uint32_t c_stat = InitEntity(mem, e_static, 0x10060200u, 0x10060400u, 0x55550001ull, 0xCAFE0001u, true);
  const uint32_t p_stat = 0x10060600u;
  const uint32_t r_stat = 0x10060800u;
  mem.EnsureRange(p_stat, 0x60u);
  mem.EnsureRange(r_stat, 0xE0u);
  mem.Put32(p_stat, 0x82007258u);
  mem.PutF(p_stat + 0x20u, 1.0f);
  mem.PutF(p_stat + 0x3Cu, 1.0f);
  mem.Put32(e_static + 0x7Cu, p_stat);
  InitConstructedLook(mem, r_stat);
  mem.Put32(r_stat + 0xD0u, 42u);
  mem.Put32(r_stat + 0x60u, 0x000000FFu);
  AddComponent(mem, e_static, c_stat, 3u, r_stat);

  // Dynamic creature entity with attachment and MultiMesh flag.
  uint32_t c_dyn = InitEntity(mem, e_dyn, 0x10061200u, 0x10061400u, 0x66660002ull, 0u, true);
  const uint32_t p_dyn = 0x10061600u;
  const uint32_t r_dyn = 0x10061800u;
  const uint32_t mm_comp = 0x10061A00u;
  const uint32_t mm_vec = 0x10061B00u;
  const uint32_t att_comp = 0x10061C00u;
  const uint32_t att_sent = 0x10061D00u;
  const uint32_t att_link = 0x10061D40u;
  const uint32_t att_rec = 0x10061E00u;
  const uint32_t att_slot = 0x10061F00u;
  const uint32_t comp20 = 0x10061F40u;
  const uint32_t comp4 = 0x10061F80u;
  mem.EnsureRange(p_dyn, 0x60u);
  mem.EnsureRange(r_dyn, 0xE0u);
  mem.EnsureRange(mm_comp, 0x30u);
  mem.EnsureRange(mm_vec, 128u);
  mem.EnsureRange(att_comp, 32u);
  mem.EnsureRange(att_sent, 16u);
  mem.EnsureRange(att_link, 16u);
  mem.EnsureRange(att_rec, 160u);
  mem.EnsureRange(att_slot, 8u);
  mem.EnsureRange(comp20, 32u);
  mem.EnsureRange(comp4, 32u);
  mem.EnsureRange(e_child, 0xA0u);

  mem.Put32(p_dyn, 0x82007258u);
  mem.PutF(p_dyn + 0x20u, 5.0f);
  mem.PutF(p_dyn + 0x24u, 6.0f);
  mem.PutF(p_dyn + 0x28u, 7.0f);
  mem.PutF(p_dyn + 0x3Cu, 1.0f);
  mem.Put32(e_dyn + 0x7Cu, p_dyn);
  InitConstructedLook(mem, r_dyn);
  mem.Put32(r_dyn + 0xD0u, 15u);
  mem.Put32(r_dyn + 0x60u, 0x00FF00FFu);
  mem.Put32(r_dyn + 0x8Cu, 0x08u);
  mem.Put32(comp4 + 0x18u, 0xAABB1122u);
  mem.Put32(mm_comp + 0x14u, mm_vec);
  mem.Put32(mm_comp + 0x18u, mm_vec + 64u);
  mem.Put32(mm_comp + 0x1Cu, mm_vec + 64u);
  mem.Put32(mm_vec + 4u, 0x99887766u);
  mem.Put32(mm_vec + 0x38u, 0x2000u);

  mem.Put8(e_child + 144u, 0x40u);
  mem.Put32(att_slot, e_child);
  mem.Put32(att_comp + 16u, att_sent);
  mem.Put32(att_sent + 0u, att_link);
  mem.Put32(att_link + 0u, att_sent);
  mem.Put32(att_link + 8u, att_rec);
  mem.Put32(att_rec + 4u, att_slot);
  mem.Put32(att_rec + 12u, 2u);
  mem.Put32(att_rec + 144u, 9u);
  const uint32_t att_rep = 0x10061F90u;
  mem.PutStringRep(att_rep, 0x10061FA0u, "DummyRight");
  mem.Put32(att_rec + 8u, att_rep);
  mem.PutF(att_rec + 0x50u + 0u, 1.0f);
  mem.PutF(att_rec + 0x50u + 60u, 1.0f);

  AddComponent(mem, e_dyn, c_dyn, 3u, r_dyn);
  AddComponent(mem, e_dyn, c_dyn, 4u, comp4);
  AddComponent(mem, e_dyn, c_dyn, 5u, mm_comp);
  AddComponent(mem, e_dyn, c_dyn, 20u, comp20);
  AddComponent(mem, e_dyn, c_dyn, 22u, att_comp);

  // Verify standalone readers.
  uint32_t dl[4]{};
  Require(walk::ReadDeactivatedLayers(mem, wm, dl, 4u) == 1u && dl[0] == 0xABCD0001u,
          "ReadDeactivatedLayers extracts layer hash");
  uint64_t dead[4]{};
  Require(walk::ReadDeadEntities(mem, em, dead, 4u) == 1u && dead[0] == 0x1111222233334444ull,
          "ReadDeadEntities extracts 64-bit uid");

  // Publish step with owned record 0xCAFE0001: static entity stays consumed, dynamic emits spawn + attachment.
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
  const uint32_t owned[1] = {0xCAFE0001u};
  refii_bridge_static_world_set_owned_records(owned, 1u);

  walk::PublishGuestStep(mem, em, wm, 1ull, 1u, e_dyn, 0u, translate);

  RefiiStaticWorldEvent sw[8]{};
  const uint32_t swn = refii_bridge_static_world_drain(sw, 8u);
  bool saw_zone = false;
  bool saw_layer = false;
  bool saw_dead = false;
  for (uint32_t i = 0u; i < swn; ++i) {
    if (sw[i].kind == REFII_STATIC_WORLD_ZONE_RESOLVED && sw[i].record_hash == 0xCAFE0001u && sw[i].param0 == 42u) {
      saw_zone = true;
    }
    if (sw[i].kind == REFII_STATIC_WORLD_LAYER_STATE && sw[i].flags == 0u && sw[i].param0 == 0xABCD0001u) {
      saw_layer = true;
    }
    if (sw[i].kind == REFII_STATIC_WORLD_DEAD_ENTITY && sw[i].flags == 1u &&
        sw[i].record_uid == 0x1111222233334444ull) {
      saw_dead = true;
    }
  }
  Require(saw_zone && saw_layer && saw_dead,
          "PublishGuestStep routes stationary record, deactivated layer, and dead uid to StaticWorldState");

  RefiiEntityFrameHeader hdr{};
  RefiiEntityDelta deltas[8]{};
  const uint32_t dc = refii_bridge_entities_drain(&hdr, deltas, 8u);
  Require(dc == 1u && deltas[0].kind == REFII_ENTITY_DELTA_SPAWN && deltas[0].entity_addr == e_dyn,
          "PublishGuestStep emits only dynamic entity (stationary VFS prop filtered)");
  Require(deltas[0].model_hash == 0xAABB1122u &&
              (deltas[0].flags & REFII_ENTITY_FLAG_IS_MULTIMESH) != 0u &&
              (deltas[0].flags & REFII_ENTITY_FLAG_HAS_INTERIOR_MESH) != 0u &&
              (deltas[0].flags & REFII_ENTITY_FLAG_IS_PRINCIPAL) != 0u,
          "dynamic delta preserves model, flags, and principal bit");

  uint32_t att_gen = 0u;
  RefiiAttachmentRecord att_out[4]{};
  Require(refii_bridge_entities_get_attachments(0u, &att_gen, att_out, 4u) == 1u &&
              att_out[0].child_addr == e_child && std::strcmp(att_out[0].dummy_name, "DummyRight") == 0,
          "PublishGuestStep publishes inline attachment grip record");

  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
}

void TestPlausibleGapAndAlignment() {
  // Exact live crash pointer 0x8E62852E falls in the 0x84..0x9F unmapped Xbox 360 gap AND is misaligned.
  Require(!refii::walk::PlausibleAddress(0x8E62852Eu),
          "PlausibleAddress rejects unmapped 0x84000000..0x9FFFFFFF gap");
  Require(!refii::walk::PlausibleAddress(0x84000000u),
          "PlausibleAddress rejects boundary 0x84000000");
  Require(refii::walk::PlausibleAddress(0x83FFFFFCu),
          "PlausibleAddress accepts XEX code/data below 0x84000000");
  Require(refii::walk::PlausibleAddress(0xA0000000u),
          "PlausibleAddress accepts physical address at 0xA0000000+");
  Require(!refii::walk::PlausibleAlignedPointer(0x40000002u),
          "PlausibleAlignedPointer rejects unaligned pointer");
  Require(refii::walk::PlausibleAlignedPointer(0x40000004u),
          "PlausibleAlignedPointer accepts 4-byte aligned pointer");

  SyntheticMemory mem;
  uint32_t pos[3]{}, ori[4]{}, vt = 0u;
  Require(!walk::LivePlacement(mem, 0x8E62852Eu, [](uint32_t a) { return a; }, pos, ori, &vt),
          "LivePlacement rejects 0x8E62852E before dereferencing memory");
}

void TestPartitionDeadEvictionAndCountedReconcile() {
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
  walk::StepPartitionState().ClearPartition();
  // Arm static-world partitioning with a dummy owned record distinct from e_dyn's model hash.
  const uint32_t owned[1] = {0xCAFE9999u};
  refii_bridge_static_world_set_owned_records(owned, 1u);

  SyntheticMemory mem;
  const uint32_t wm = 0x10070000u;
  const uint32_t em = 0x10071000u;
  const uint32_t list_head = 0x10072000u;
  const uint32_t e_dyn = 0x10073000u;
  const uint32_t place = 0x10074000u;
  const uint32_t look = 0x10075000u;
  const uint32_t pairs = 0x10076000u;
  for (uint32_t a : {wm, em, list_head, e_dyn, place, look, pairs}) {
    mem.EnsureRange(a, 0x100u);
  }

  mem.Put32(em + 8u, list_head);
  mem.Put32(em + 0x10u, 256u);  // >= 256 arms partition incremental tracking
  mem.Put32(list_head + 0u, 0u);
  mem.Put32(list_head + 8u, e_dyn);

  mem.Put8(e_dyn + 144u, 0x40u);  // Live
  mem.Put32(e_dyn + 0x24u, (1u << 3u));
  mem.Put32(e_dyn + 0x48u, pairs);
  mem.Put32(e_dyn + 0x4Cu, pairs + 8u);
  mem.Put32(e_dyn + 0x7Cu, place);
  InitConstructedLook(mem, look);
  mem.Put32(pairs + 0u, 3u);
  mem.Put32(pairs + 4u, look);

  mem.Put32(place + 0u, 0x82007258u);
  mem.PutF(place + 0x20u, 10.0f);
  mem.PutF(place + 0x24u, 20.0f);
  mem.PutF(place + 0x28u, 30.0f);
  mem.PutF(place + 0x3Cu, 1.0f);

  mem.Put32(look + 0x2Cu, 0x11223344u);  // model hash
  mem.PutF(look + 0x30u, 1.0f);          // scale
  mem.Put32(look + 0x84u, 0x000000FFu);

  walk::HooksCallbacks cb{};
  cb.enable_partition = true;
  auto identity = [](uint32_t a) { return a; };

  // Step 1: full reconcile adds e_dyn to StepPartitionState.dynamic_entities.
  walk::PublishGuestStep(mem, em, wm, 1ull, 1u, e_dyn, 0u, identity, cb);
  Require(walk::StepPartitionState().dynamic_entities.size() == 1u,
          "partition tracks live dynamic entity");

  // Mark entity dead (!Live) without NotifyEntityDestroyed: Step 2 must evict it immediately.
  mem.Put8(e_dyn + 144u, 0x00u);
  walk::PublishGuestStep(mem, em, wm, 2ull, 2u, e_dyn, 0u, identity, cb);
  Require(walk::StepPartitionState().dynamic_entities.empty() &&
              walk::StepPartitionState().dynamic_set.empty(),
          "StepPartitionState evicts dead !Live entities from dynamic_entities immediately");

  // Re-populate with 1 live dynamic entity, then simulate counted drop with an unrelated notify
  // so delta != adds - destroys triggers ClearPartition() full reconcile cleanly.
  mem.Put8(e_dyn + 144u, 0x40u);
  walk::PublishGuestStep(mem, em, wm, 3ull, 3u, e_dyn, 0u, identity, cb);
  Require(walk::StepPartitionState().dynamic_entities.size() == 1u,
          "reconcile re-adds live entity when tracked_total == 0");
  walk::NotifyEntityAdded(0x10079000u);
  mem.Put32(em + 0x10u, 260u);  // +4 counted delta vs +1 net notify -> triggers full reconcile
  walk::PublishGuestStep(mem, em, wm, 4ull, 4u, e_dyn, 0u, identity, cb);
  Require(walk::StepPartitionState().last_counted == 260u &&
              walk::StepPartitionState().dynamic_entities.size() == 1u,
          "counted delta mismatch triggers ClearPartition full reconcile");

  walk::StepPartitionState().ClearPartition();
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
}

bool g_override_stated_appearance = false;

bool MockStatedAppearance(uint32_t /*renderable*/, uint32_t* out_words) {
  if (!g_override_stated_appearance) {
    return false;
  }
  const float stated[7] = {0.75f, 0.5f, 1.25f, 0.5f, 0.25f, 0.75f, 1.0f};  // alpha, camera alpha, scale, tint
  for (int i = 0; i < 7; ++i) {
    std::memcpy(&out_words[i], &stated[i], sizeof(float));
  }
  out_words[7] = 2u | 4u;  // saturation, no alpha depth; not drawable
  return true;
}

void TestAppearanceIsStatedOnly() {
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
  walk::StepPartitionState().ClearPartition();

  SyntheticMemory mem;
  auto identity = [](uint32_t a) { return a; };

  const uint32_t wm = 0x10080000u;
  const uint32_t em = 0x10081000u;
  const uint32_t list_head = 0x10082000u;
  const uint32_t e_pistol = 0x10083000u;
  const uint32_t place = 0x10084000u;
  const uint32_t look = 0x10085000u;
  for (uint32_t a : {wm, em, list_head, e_pistol, place, look}) {
    mem.EnsureRange(a, 0x100u);
  }

  mem.Put32(em + 8u, list_head);
  mem.Put32(em + 0x10u, 1u);
  mem.Put32(list_head + 0u, 0u);
  mem.Put32(list_head + 8u, e_pistol);

  uint32_t cursor = InitEntity(mem, e_pistol, 0x10086000u, 0x10087000u, 0x777788889999AAAAull, 0u, true);
  mem.Put32(place + 0u, 0x82007258u);
  mem.PutF(place + 0x20u, 1.0f);
  mem.PutF(place + 0x24u, 2.0f);
  mem.PutF(place + 0x28u, 3.0f);
  mem.PutF(place + 0x3Cu, 1.0f);
  mem.Put32(e_pistol + 0x7Cu, place);

  // The renderable's own fields say something else entirely: the walk never reads them.
  InitConstructedLook(mem, look);
  mem.PutF(look + 0x50u, 0.50f);
  mem.PutF(look + 0x54u, 0.25f);
  mem.PutF(look + 0x58u, 0.75f);
  mem.PutF(look + 0x5Cu, 1.00f);
  mem.PutF(look + 0x6Cu, 1.25f);
  mem.PutF(look + 0x70u, 0.75f);
  mem.PutF(look + 0x74u, 0.50f);
  mem.Put8(look + 0xC5u, 0u);
  mem.Put8(look + 0xC4u, 1u);
  mem.Put8(look + 0xC0u, 1u);
  AddComponent(mem, e_pistol, cursor, 3u, look);

  walk::HooksCallbacks cb{};
  cb.stated_appearance = &MockStatedAppearance;

  // Nothing stated: the constructor's look (CECGraphicAppearance_Ctor: tint, scale, alphas 1.0,
  // drawable, no saturation; +0xC0 is the definition's, 0 until vf8 states it).
  g_override_stated_appearance = false;
  walk::PublishGuestStep(mem, em, wm, 1ull, 1u, e_pistol, 0u, identity, cb);
  RefiiEntityFrameHeader hdr{};
  RefiiEntityDelta deltas[4]{};
  uint32_t count = refii_bridge_entities_drain(&hdr, deltas, 4u);
  Require(count == 1u, "pistol entity emitted on first step");
  Require((deltas[0].appearance_flags & 7u) == 1u,
          "unstated renderable is drawable with no saturation and no alpha-depth flag, whatever its fields hold");
  Require(Near(deltas[0].alpha, 1.0f) && Near(deltas[0].camera_alpha, 1.0f) && Near(deltas[0].scale, 1.0f) &&
              Near(deltas[0].tint[0], 1.0f) && Near(deltas[0].tint[1], 1.0f) && Near(deltas[0].tint[2], 1.0f),
          "unstated renderable takes the constructor's alpha, camera alpha, scale and tint");

  // Stated: exactly the statement.
  g_override_stated_appearance = true;
  walk::PublishGuestStep(mem, em, wm, 2ull, 2u, e_pistol, 0u, identity, cb);
  count = refii_bridge_entities_drain(&hdr, deltas, 4u);
  Require(count == 1u && (deltas[0].appearance_flags & 7u) == 6u,
          "stated flags are the statement's (hidden, saturation, no alpha depth)");
  Require(Near(deltas[0].alpha, 0.75f) && Near(deltas[0].camera_alpha, 0.5f) && Near(deltas[0].scale, 1.25f) &&
              Near(deltas[0].tint[0], 0.5f) && Near(deltas[0].tint[1], 0.25f) && Near(deltas[0].tint[2], 0.75f),
          "stated alpha, camera alpha, scale and tint are the statement's");

  g_override_stated_appearance = false;
  walk::StepPartitionState().ClearPartition();
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
}

SyntheticMemory* g_snapshot_memory = nullptr;

bool CopySynthetic(const uint8_t* /*base*/, uint32_t address, void* out, std::size_t size) {
  std::memcpy(out, g_snapshot_memory->At(address), size);
  return true;
}

uint32_t StatedPartCount(uint32_t entity) {
  uint32_t hashes[REFII_MORPH_PARTS_MAX]{};
  uint32_t built = 0u;
  uint64_t displaced = 0u;
  uint32_t generation = 0u;
  return refii_bridge_morph_parts_read(entity, 0u, hashes, REFII_MORPH_PARTS_MAX, &built, &displaced, &generation);
}

/// A shock takes a creature's morph out of the active list, draws its skeleton instead, rebuilds the
/// morph while it is out and links it again.
void TestMeshSwapRefreshesModelAndParts() {
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
  walk::StepPartitionState().ClearPartition();
  const uint32_t owned[1] = {0xCAFE9999u};
  refii_bridge_static_world_set_owned_records(owned, 1u);

  SyntheticMemory mem;
  const uint32_t wm = 0x10080000u;
  const uint32_t em = 0x10081000u;
  const uint32_t list_head = 0x10082000u;
  const uint32_t entity = 0x10083000u;
  const uint32_t place = 0x10084000u;
  const uint32_t look = 0x10085000u;
  const uint32_t pairs = 0x10086000u;
  const uint32_t anim_mesh = 0x10087000u;
  const uint32_t morph = 0x10088000u;
  const uint32_t source = 0x10089000u;
  const uint32_t sentinel = 0x1008A000u;
  const uint32_t link = 0x1008B000u;
  for (uint32_t a : {wm, em, list_head, entity, place, pairs, anim_mesh, morph, source, sentinel, link}) {
    mem.EnsureRange(a, 0x100u);
  }

  mem.Put32(em + 8u, list_head);
  mem.Put32(em + 0x10u, 256u);
  mem.Put32(list_head + 8u, entity);
  mem.Put8(entity + 144u, 0x40u);
  mem.Put32(entity + 0x24u, (1u << 3u) | (1u << 6u) | (1u << 17u));
  mem.Put32(entity + 0x48u, pairs);
  mem.Put32(entity + 0x4Cu, pairs + 24u);
  mem.Put32(entity + 0x7Cu, place);
  InitConstructedLook(mem, look);
  mem.Put32(pairs + 0u, 3u);
  mem.Put32(pairs + 4u, look);
  mem.Put32(pairs + 8u, 6u);
  mem.Put32(pairs + 12u, anim_mesh);
  mem.Put32(pairs + 16u, 17u);
  mem.Put32(pairs + 20u, morph);
  mem.Put32(place + 0u, 0x82007258u);
  mem.PutF(place + 0x3Cu, 1.0f);
  mem.Put32(morph + 4u, entity);
  mem.Put32(morph + 0x28u, source);
  mem.Put32(morph + 0x2Cu, source + 8u);
  mem.Put32(source + 0u, 0x11111111u);
  mem.Put32(source + 4u, 0x22222222u);
  mem.Put32(look + 0x10u, sentinel);
  mem.Put32(link + 0u, sentinel);
  mem.Put32(link + 8u, morph + 0x0Cu);
  const auto link_morph = [&](bool linked) { mem.Put32(sentinel, linked ? link : sentinel); };

  walk::HooksCallbacks cb{};
  cb.enable_partition = true;
  auto identity = [](uint32_t a) { return a; };
  RefiiEntityFrameHeader header{};
  RefiiEntityDelta deltas[4]{};

  link_morph(true);
  walk::PublishGuestStep(mem, em, wm, 1ull, 1u, 0u, 0u, identity, cb);
  Require(refii_bridge_entities_drain(&header, deltas, 4u) == 1u && deltas[0].model_hash == 0u,
          "a morph creature states no model of its own");
  Require(StatedPartCount(entity) == 2u, "a linked morph states its parts");

  // The guest's changed bit alone, as when the entity was marked before an earlier step.
  link_morph(false);
  mem.Put32(anim_mesh + 0x20u, 0x48A82A60u);
  mem.Put32(look + 0x90u, 0x84u);
  walk::PublishGuestStep(mem, em, wm, 2ull, 2u, 0u, 0u, identity, cb);
  Require(refii_bridge_entities_drain(&header, deltas, 4u) == 1u && deltas[0].model_hash == 0x48A82A60u,
          "the changed bit makes the walk read the mesh drawn in the morph's place");
  Require(StatedPartCount(entity) == 0u, "the changed bit makes the walk drop the unlinked morph's parts");

  link_morph(true);
  mem.Put32(anim_mesh + 0x20u, 0u);
  walk::PublishGuestStep(mem, em, wm, 3ull, 3u, 0u, 0u, identity, cb);
  Require(refii_bridge_entities_drain(&header, deltas, 4u) == 1u && deltas[0].model_hash == 0u,
          "the changed bit makes the walk drop the swapped mesh");
  Require(StatedPartCount(entity) == 2u, "the changed bit makes the walk read the relinked morph's parts");

  mem.Put32(look + 0x90u, 4u);
  link_morph(false);
  g_snapshot_memory = &mem;
  const uint8_t base = 0u;
  const refii::hostcore::GuestMemoryView view{&base, CopySynthetic};
  refii::hostcore::CaptureAppearanceSnapshot(
      view, entity, refii::hostcore::kFable2AppearanceCaptureLayout,
      [&](uint32_t, uint8_t id) { return id == 3u ? look : id == 17u ? morph : 0u; });
  g_snapshot_memory = nullptr;
  Require(StatedPartCount(entity) == 2u, "a rebuild while the morph is out states no empty part list");

  walk::StepPartitionState().ClearPartition();
  refii_bridge_static_world_clear();
  refii_bridge_entities_clear();
}

}  // namespace

int main() {
  TestLiveAndEntityComponentCrossPage();
  TestPlacementsAndDelegates();
  TestModelAttachmentsLayersDeadAndPublishStep();
  TestPlausibleGapAndAlignment();
  TestPartitionDeadEvictionAndCountedReconcile();
  TestAppearanceIsStatedOnly();
  TestMeshSwapRefreshesModelAndParts();
  if (g_failures != 0) {
    std::fprintf(stderr, "refii_entity_walk_test: %d failure(s)\n", g_failures);
    return 1;
  }
  std::printf("refii_entity_walk_test: PASS\n");
  return 0;
}
