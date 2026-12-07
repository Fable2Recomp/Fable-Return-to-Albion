// refii — shared appearance stated cache (core/payload_bridge.h):
//   - per-part morph targets (PartMorphs)
//   - per-original-texture layer composites / overlays / swaps / colour masks (TextureLayers)
//   - guest-captured built parts & eye models (MorphParts)
//   - guest-captured body-cluster cover sets from rebuilt std::set<LHString> RB-trees (PartHides)
//   - coalesced dirty-appearance event queue (RefiiHostDrainAppearanceDirty)
//
// All tables link into refii_runtime so guest hooks write synchronously on the guest thread
// while RB-trees and staging buffers are live, and hostcore exports read with generation
// fast-skip (REFII_STATED_UNCHANGED_SENTINEL before any memcpy/formatting).

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>

#include "core/payload_bridge.h"

namespace {

constexpr uint32_t kMorphSlots = 1024u;
constexpr uint32_t kProbes = 32u;
constexpr uint32_t kLayerSlots = 512u;
constexpr uint32_t kMaxDirtyEvents = 4096u;

uint32_t BumpNonZeroGen(uint32_t& gen) {
  ++gen;
  if (gen == 0u || gen == REFII_STATED_UNCHANGED_SENTINEL) {
    gen = 1u;
  }
  return gen;
}

uint32_t SlotFor(uint32_t entity, uint32_t slots) {
  return ((entity * 2654435761u) >> 12) & (slots - 1u);
}

// --- Dirty appearance queue ----------------------------------------------------------------

std::mutex g_dirty_lock;
std::unordered_map<uint32_t, uint32_t> g_dirty_masks;
std::vector<uint32_t> g_dirty_order;
bool g_dirty_overflow = false;

void EnqueueDirty(uint32_t entity, uint32_t mask) {
  if (entity == 0u || mask == 0u) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_dirty_lock);
  auto it = g_dirty_masks.find(entity);
  if (it != g_dirty_masks.end()) {
    it->second |= mask;
    return;
  }
  if (g_dirty_order.size() >= kMaxDirtyEvents) {
    g_dirty_overflow = true;
    return;
  }
  g_dirty_masks.emplace(entity, mask);
  g_dirty_order.push_back(entity);
}

void ClearDirtyFor(uint32_t entity) {
  if (entity == 0u) {
    return;
  }
  std::lock_guard<std::mutex> guard(g_dirty_lock);
  g_dirty_masks.erase(entity);
}

// --- Part morphs: per entity, per base model, the stated {target, weight} pairs. ------------

struct PartEntry {
  uint32_t base = 0u;
  uint32_t count = 0u;
  uint64_t stamp = 0u;
  uint32_t pairs[REFII_PART_MORPH_TARGETS * 2u] = {};
};

struct EntityParts {
  uint32_t entity = 0u;
  uint32_t generation = 0u;
  PartEntry parts[REFII_PART_MORPH_PARTS];
};

std::mutex g_morph_lock;
EntityParts* g_morphs = nullptr;
uint64_t g_morph_statements = 0u;
uint64_t g_morph_morphed = 0u;
uint64_t g_morph_stamp = 0u;

EntityParts* MorphRecords() {
  if (g_morphs == nullptr) {
    g_morphs = new EntityParts[kMorphSlots]();
  }
  return g_morphs;
}

EntityParts* FindMorphs(uint32_t entity) {
  EntityParts* records = MorphRecords();
  const uint32_t start = SlotFor(entity, kMorphSlots);
  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    EntityParts& record = records[(start + probe) & (kMorphSlots - 1u)];
    if (record.entity == entity) {
      return &record;
    }
  }
  return nullptr;
}

bool Empty(const EntityParts& record) {
  for (const PartEntry& part : record.parts) {
    if (part.count != 0u) {
      return false;
    }
  }
  return true;
}

EntityParts* ClaimMorphs(uint32_t entity) {
  if (EntityParts* found = FindMorphs(entity); found != nullptr) {
    return found;
  }
  EntityParts* records = MorphRecords();
  const uint32_t start = SlotFor(entity, kMorphSlots);
  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    EntityParts& record = records[(start + probe) & (kMorphSlots - 1u)];
    if (record.entity == 0u || Empty(record)) {
      const uint32_t generation = record.generation;
      record = EntityParts{};
      record.entity = entity;
      record.generation = generation == 0u ? 1u : generation;
      return &record;
    }
  }
  return nullptr;
}

// --- Texture layers: per entity, per original texture and kind, the stated layers. ----------

struct Composite {
  uint32_t original = 0u;
  uint32_t kind = 0u;
  uint32_t count = 0u;
  uint32_t layers[REFII_TEXTURE_LAYERS_PER_TEXTURE * REFII_TEXTURE_LAYER_WORDS] = {};
};

struct EntityLayers {
  uint32_t entity = 0u;
  uint32_t generation = 0u;
  uint32_t used = 0u;
  Composite textures[REFII_TEXTURE_LAYER_TEXTURES];
};

std::mutex g_layer_lock;
EntityLayers* g_layers = nullptr;
uint64_t g_layer_statements = 0u;
uint64_t g_layer_dropped = 0u;
std::atomic<uint64_t> g_clear_epoch{1ull};
thread_local EntityLayers t_staging;
thread_local bool t_staging_active = false;
thread_local uint64_t t_staging_epoch = 0ull;

EntityLayers* LayerRecords() {
  if (g_layers == nullptr) {
    g_layers = new EntityLayers[kLayerSlots]();
  }
  return g_layers;
}

EntityLayers* FindLayers(uint32_t entity) {
  EntityLayers* records = LayerRecords();
  const uint32_t start = SlotFor(entity, kLayerSlots);
  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    EntityLayers& record = records[(start + probe) & (kLayerSlots - 1u)];
    if (record.entity == entity) {
      return &record;
    }
  }
  return nullptr;
}

EntityLayers* ClaimLayers(uint32_t entity) {
  if (EntityLayers* found = FindLayers(entity); found != nullptr) {
    return found;
  }
  EntityLayers* records = LayerRecords();
  const uint32_t start = SlotFor(entity, kLayerSlots);
  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    EntityLayers& record = records[(start + probe) & (kLayerSlots - 1u)];
    if (record.entity == 0u || record.used == 0u) {
      const uint32_t generation = record.generation;
      record.entity = entity;
      record.used = 0u;
      record.generation = generation == 0u ? 1u : generation;
      return &record;
    }
  }
  return nullptr;
}

void Append(EntityLayers& record, uint32_t original, uint32_t kind, const uint32_t* layers,
            uint32_t count, bool* changed) {
  Composite* texture = nullptr;
  for (uint32_t i = 0u; i < record.used; ++i) {
    if (record.textures[i].original == original && record.textures[i].kind == kind) {
      texture = &record.textures[i];
      break;
    }
  }

  const size_t bytes = sizeof(uint32_t) * count * REFII_TEXTURE_LAYER_WORDS;
  if (texture != nullptr && texture->count == count &&
      std::memcmp(texture->layers, layers, bytes) == 0) {
    return;
  }

  if (texture == nullptr) {
    if (record.used >= REFII_TEXTURE_LAYER_TEXTURES) {
      ++g_layer_dropped;
      return;
    }
    texture = &record.textures[record.used++];
  }

  texture->original = original;
  texture->kind = kind;
  texture->count = count;
  std::memcpy(texture->layers, layers, bytes);
  *changed = true;
}

bool SameContent(const EntityLayers& a, const EntityLayers& b) {
  if (a.used != b.used) {
    return false;
  }
  for (uint32_t i = 0u; i < a.used; ++i) {
    const Composite& x = a.textures[i];
    const Composite& y = b.textures[i];
    if (x.original != y.original || x.kind != y.kind || x.count != y.count ||
        std::memcmp(x.layers, y.layers, sizeof(uint32_t) * x.count * REFII_TEXTURE_LAYER_WORDS) != 0) {
      return false;
    }
  }
  return true;
}

void Commit(uint32_t* out_committed_entity) {
  if (!t_staging_active) {
    return;
  }
  t_staging_active = false;
  if (t_staging_epoch != g_clear_epoch.load(std::memory_order_acquire)) {
    return;
  }
  EntityLayers* live =
      t_staging.used == 0u ? FindLayers(t_staging.entity) : ClaimLayers(t_staging.entity);
  if (live == nullptr) {
    if (t_staging.used != 0u) {
      ++g_layer_dropped;
    }
    return;
  }
  if (SameContent(*live, t_staging)) {
    return;
  }
  live->used = t_staging.used;
  std::memcpy(live->textures, t_staging.textures, sizeof(Composite) * t_staging.used);
  BumpNonZeroGen(live->generation);
  if (out_committed_entity != nullptr) {
    *out_committed_entity = t_staging.entity;
  }
}

// --- MorphParts & PartHides: guest-captured inside RebuildParts ---------------------------

struct MorphPartsRecord {
  uint32_t generation = 1u;
  uint32_t built_count = 0u;
  uint64_t displaced_mask = 0ull;
  std::vector<uint32_t> hashes;
};

struct PartHideEntry {
  uint32_t model_hash = 0u;
  int32_t sort_layer = 0;
  uint8_t is_body_part = 0u;
  uint8_t is_opaque = 1u;
  std::string names_csv;

  bool operator==(const PartHideEntry& other) const {
    return model_hash == other.model_hash && sort_layer == other.sort_layer &&
           is_body_part == other.is_body_part && is_opaque == other.is_opaque &&
           names_csv == other.names_csv;
  }
};

struct PartHidesRecord {
  uint32_t generation = 1u;
  std::vector<PartHideEntry> parts;
};

std::mutex g_built_lock;
std::unordered_map<uint32_t, MorphPartsRecord> g_morph_parts;
std::unordered_map<uint32_t, PartHidesRecord> g_part_hides;

}  // namespace

extern "C" {

void refii_bridge_part_morph_stated(uint32_t entity, uint32_t base_model, const uint32_t* pairs,
                                    uint32_t count) {
  if (entity == 0u || base_model == 0u) {
    return;
  }

  bool dirty = false;
  {
    std::lock_guard<std::mutex> guard(g_morph_lock);
    ++g_morph_statements;
    if (count != 0u) {
      ++g_morph_morphed;
    }

    EntityParts* record = count != 0u ? ClaimMorphs(entity) : FindMorphs(entity);
    if (record == nullptr) {
      return;
    }

    PartEntry* entry = nullptr;
    PartEntry* spare = nullptr;
    PartEntry* oldest = &record->parts[0];
    for (PartEntry& part : record->parts) {
      if (part.count != 0u && part.base == base_model) {
        entry = &part;
        break;
      }
      if (part.count == 0u && spare == nullptr) {
        spare = &part;
      }
      if (part.stamp < oldest->stamp) {
        oldest = &part;
      }
    }

    if (count == 0u) {
      if (entry != nullptr) {
        entry->count = 0u;
        BumpNonZeroGen(record->generation);
        dirty = true;
      }
    } else {
      if (count > REFII_PART_MORPH_TARGETS) {
        count = REFII_PART_MORPH_TARGETS;
      }

      const size_t bytes = sizeof(uint32_t) * count * 2u;
      if (entry != nullptr && entry->count == count && std::memcmp(entry->pairs, pairs, bytes) == 0) {
        entry->stamp = ++g_morph_stamp;
      } else {
        if (entry == nullptr) {
          entry = spare != nullptr ? spare : oldest;
        }
        entry->base = base_model;
        entry->count = count;
        entry->stamp = ++g_morph_stamp;
        std::memcpy(entry->pairs, pairs, bytes);
        BumpNonZeroGen(record->generation);
        dirty = true;
      }
    }
  }
  if (dirty) {
    EnqueueDirty(entity, REFII_APPEARANCE_DIRTY_PART_MORPHS);
  }
}

uint32_t refii_bridge_part_morphs_read_checked(uint32_t entity, uint32_t known_generation,
                                               uint32_t* out, uint32_t capacity,
                                               uint32_t* out_generation, uint64_t* out_statements) {
  std::lock_guard<std::mutex> guard(g_morph_lock);
  if (out_statements != nullptr) {
    *out_statements = (g_morph_statements & 0xFFFFFFFFull) | (g_morph_morphed << 32);
  }
  if (entity == 0u) {
    if (out_generation != nullptr) {
      *out_generation = 0u;
    }
    return 0u;
  }
  const EntityParts* record = FindMorphs(entity);
  if (record == nullptr) {
    if (out_generation != nullptr) {
      *out_generation = 0u;
    }
    return known_generation == 0u ? REFII_STATED_UNCHANGED_SENTINEL : 0u;
  }
  if (out_generation != nullptr) {
    *out_generation = record->generation;
  }
  if (known_generation == record->generation) {
    return REFII_STATED_UNCHANGED_SENTINEL;
  }
  if (out == nullptr || capacity == 0u) {
    return 0u;
  }

  uint32_t written = 0u;
  for (const PartEntry& part : record->parts) {
    if (part.count == 0u) {
      continue;
    }
    const uint32_t needed = 2u + part.count * 2u;
    if (written + needed > capacity) {
      break;
    }
    out[written++] = part.base;
    out[written++] = part.count;
    std::memcpy(out + written, part.pairs, sizeof(uint32_t) * part.count * 2u);
    written += part.count * 2u;
  }
  return written;
}

uint32_t refii_bridge_part_morphs_read(uint32_t entity, uint32_t* out, uint32_t capacity,
                                       uint32_t* out_generation, uint64_t* out_statements) {
  return refii_bridge_part_morphs_read_checked(entity, REFII_STATED_UNCHANGED_SENTINEL, out,
                                               capacity, out_generation, out_statements);
}

void refii_bridge_texture_layers_begin(uint32_t entity) {
  uint32_t committed_entity = 0u;
  {
    std::lock_guard<std::mutex> guard(g_layer_lock);
    if (t_staging_active && t_staging.entity != entity) {
      Commit(&committed_entity);
    }
    t_staging.entity = entity;
    t_staging.used = 0u;
    t_staging_epoch = g_clear_epoch.load(std::memory_order_acquire);
    t_staging_active = true;
  }
  if (committed_entity != 0u) {
    EnqueueDirty(committed_entity, REFII_APPEARANCE_DIRTY_TEXTURE_LAYERS);
  }
}

void refii_bridge_texture_layers_end(uint32_t entity) {
  uint32_t committed_entity = 0u;
  {
    std::lock_guard<std::mutex> guard(g_layer_lock);
    if (t_staging_active && t_staging.entity == entity) {
      Commit(&committed_entity);
    }
  }
  if (committed_entity != 0u) {
    EnqueueDirty(committed_entity, REFII_APPEARANCE_DIRTY_TEXTURE_LAYERS);
  }
}

void refii_bridge_texture_layers_stated(uint32_t entity, uint32_t original, uint32_t kind,
                                        const uint32_t* layers, uint32_t count) {
  if (entity == 0u || (original == 0u && kind != 2u) || layers == nullptr || count == 0u) {
    return;
  }

  bool dirty = false;
  {
    std::lock_guard<std::mutex> guard(g_layer_lock);
    ++g_layer_statements;

    if (count > REFII_TEXTURE_LAYERS_PER_TEXTURE) {
      count = REFII_TEXTURE_LAYERS_PER_TEXTURE;
      ++g_layer_dropped;
    }

    bool changed = false;
    if (t_staging_active && t_staging.entity == entity) {
      if (t_staging_epoch == g_clear_epoch.load(std::memory_order_acquire)) {
        Append(t_staging, original, kind, layers, count, &changed);
      }
      return;
    }

    EntityLayers* record = ClaimLayers(entity);
    if (record == nullptr) {
      ++g_layer_dropped;
      return;
    }
    Append(*record, original, kind, layers, count, &changed);
    if (changed) {
      BumpNonZeroGen(record->generation);
      dirty = true;
    }
  }
  if (dirty) {
    EnqueueDirty(entity, REFII_APPEARANCE_DIRTY_TEXTURE_LAYERS);
  }
}

uint32_t refii_bridge_texture_layers_read_checked(uint32_t entity, uint32_t known_generation,
                                                  uint32_t* out, uint32_t capacity,
                                                  uint32_t kind_mask, uint32_t* out_generation,
                                                  uint64_t* out_statements) {
  std::lock_guard<std::mutex> guard(g_layer_lock);
  if (out_statements != nullptr) {
    *out_statements = g_layer_statements;
  }
  if (entity == 0u) {
    if (out_generation != nullptr) {
      *out_generation = 0u;
    }
    return 0u;
  }
  const EntityLayers* record = FindLayers(entity);
  if (record == nullptr) {
    if (out_generation != nullptr) {
      *out_generation = 0u;
    }
    return known_generation == 0u ? REFII_STATED_UNCHANGED_SENTINEL : 0u;
  }
  if (out_generation != nullptr) {
    *out_generation = record->generation;
  }
  if (known_generation == record->generation) {
    return REFII_STATED_UNCHANGED_SENTINEL;
  }
  if (out == nullptr || capacity == 0u) {
    return 0u;
  }

  uint32_t written = 0u;
  for (uint32_t i = 0u; i < record->used; ++i) {
    const Composite& texture = record->textures[i];
    if (texture.kind >= 32u || ((kind_mask >> texture.kind) & 1u) == 0u) {
      continue;
    }
    const uint32_t needed = 2u + texture.count * REFII_TEXTURE_LAYER_WORDS;
    if (written + needed > capacity) {
      break;
    }
    out[written++] = texture.original;
    out[written++] = texture.count | (texture.kind << 16);
    std::memcpy(out + written, texture.layers,
                sizeof(uint32_t) * texture.count * REFII_TEXTURE_LAYER_WORDS);
    written += texture.count * REFII_TEXTURE_LAYER_WORDS;
  }
  return written;
}

uint32_t refii_bridge_texture_layers_read(uint32_t entity, uint32_t* out, uint32_t capacity,
                                          uint32_t kind_mask, uint32_t* out_generation,
                                          uint64_t* out_statements) {
  return refii_bridge_texture_layers_read_checked(
      entity, REFII_STATED_UNCHANGED_SENTINEL, out, capacity, kind_mask, out_generation, out_statements);
}

void refii_bridge_morph_parts_set(uint32_t entity, const uint32_t* hashes, uint32_t count,
                                  uint32_t built_count, uint64_t displaced_mask) {
  if (entity == 0u) {
    return;
  }
  const uint32_t clamped = count > REFII_MORPH_PARTS_MAX ? REFII_MORPH_PARTS_MAX : count;
  bool dirty = false;
  {
    std::lock_guard<std::mutex> guard(g_built_lock);
    MorphPartsRecord& record = g_morph_parts[entity];
    const bool same = record.built_count == built_count &&
                      record.displaced_mask == displaced_mask &&
                      record.hashes.size() == clamped &&
                      (clamped == 0u || std::memcmp(record.hashes.data(), hashes, clamped * sizeof(uint32_t)) == 0);
    if (!same) {
      record.built_count = built_count;
      record.displaced_mask = displaced_mask;
      record.hashes.assign(hashes, hashes + clamped);
      BumpNonZeroGen(record.generation);
      dirty = true;
    }
  }
  if (dirty) {
    EnqueueDirty(entity, REFII_APPEARANCE_DIRTY_MORPH_PARTS);
  }
}

uint32_t refii_bridge_morph_parts_read(uint32_t entity, uint32_t known_generation,
                                       uint32_t* out_hashes, uint32_t max_hashes,
                                       uint32_t* out_built, uint64_t* out_displaced_mask,
                                       uint32_t* out_generation) {
  std::lock_guard<std::mutex> guard(g_built_lock);
  auto it = g_morph_parts.find(entity);
  if (entity == 0u || it == g_morph_parts.end()) {
    if (out_built != nullptr) *out_built = 0u;
    if (out_displaced_mask != nullptr) *out_displaced_mask = 0ull;
    if (out_generation != nullptr) *out_generation = 0u;
    return (entity != 0u && known_generation == 0u) ? REFII_STATED_UNCHANGED_SENTINEL : 0u;
  }
  const MorphPartsRecord& record = it->second;
  if (out_built != nullptr) *out_built = record.built_count;
  if (out_displaced_mask != nullptr) *out_displaced_mask = record.displaced_mask;
  if (out_generation != nullptr) *out_generation = record.generation;
  if (known_generation == record.generation) {
    return REFII_STATED_UNCHANGED_SENTINEL;
  }
  if (out_hashes == nullptr || max_hashes == 0u) {
    return 0u;
  }
  const uint32_t copy_count =
      static_cast<uint32_t>(record.hashes.size()) < max_hashes
          ? static_cast<uint32_t>(record.hashes.size())
          : max_hashes;
  if (copy_count != 0u) {
    std::memcpy(out_hashes, record.hashes.data(), copy_count * sizeof(uint32_t));
  }
  return copy_count;
}

void refii_bridge_part_hides_set(uint32_t entity, const RefiiPartHidePartInput* parts,
                                 uint32_t part_count) {
  if (entity == 0u) {
    return;
  }
  std::vector<PartHideEntry> next;
  next.reserve(part_count);
  for (uint32_t i = 0u; i < part_count && parts != nullptr; ++i) {
    PartHideEntry entry;
    entry.model_hash = parts[i].model_hash;
    entry.sort_layer = parts[i].sort_layer;
    entry.is_body_part = parts[i].is_body_part != 0u ? 1u : 0u;
    entry.is_opaque = parts[i].is_opaque != 0u ? 1u : 0u;
    if (parts[i].names_csv != nullptr) {
      entry.names_csv = parts[i].names_csv;
    }
    next.push_back(std::move(entry));
  }

  bool dirty = false;
  {
    std::lock_guard<std::mutex> guard(g_built_lock);
    PartHidesRecord& record = g_part_hides[entity];
    if (record.parts != next) {
      record.parts = std::move(next);
      BumpNonZeroGen(record.generation);
      dirty = true;
    }
  }
  if (dirty) {
    EnqueueDirty(entity, REFII_APPEARANCE_DIRTY_PART_HIDES);
  }
}

void refii_bridge_part_hides_set_opacities(uint32_t entity, const uint8_t* opaque_flags,
                                           uint32_t part_count) {
  if (entity == 0u || opaque_flags == nullptr || part_count == 0u) {
    return;
  }
  bool dirty = false;
  {
    std::lock_guard<std::mutex> guard(g_built_lock);
    auto it = g_part_hides.find(entity);
    if (it == g_part_hides.end()) {
      return;
    }
    PartHidesRecord& record = it->second;
    const uint32_t count =
        part_count < static_cast<uint32_t>(record.parts.size())
            ? part_count
            : static_cast<uint32_t>(record.parts.size());
    for (uint32_t i = 0u; i < count; ++i) {
      const uint8_t flag = opaque_flags[i] != 0u ? 1u : 0u;
      if (record.parts[i].is_opaque != flag) {
        record.parts[i].is_opaque = flag;
        dirty = true;
      }
    }
    if (dirty) {
      BumpNonZeroGen(record.generation);
    }
  }
  if (dirty) {
    EnqueueDirty(entity, REFII_APPEARANCE_DIRTY_PART_HIDES);
  }
}

uint32_t refii_bridge_part_hides_read(uint32_t entity, uint32_t known_generation, char* out_text,
                                      uint32_t text_capacity, uint32_t* out_generation) {
  std::lock_guard<std::mutex> guard(g_built_lock);
  auto it = g_part_hides.find(entity);
  if (entity == 0u || it == g_part_hides.end()) {
    if (out_generation != nullptr) *out_generation = 0u;
    if (out_text != nullptr && text_capacity != 0u) out_text[0] = '\0';
    return (entity != 0u && known_generation == 0u) ? REFII_STATED_UNCHANGED_SENTINEL : 0u;
  }
  const PartHidesRecord& record = it->second;
  if (out_generation != nullptr) {
    *out_generation = record.generation;
  }
  if (known_generation == record.generation) {
    return REFII_STATED_UNCHANGED_SENTINEL;
  }
  if (out_text == nullptr || text_capacity < 2u) {
    return 0u;
  }
  out_text[0] = '\0';
  uint32_t used = 0u;
  auto put = [&](const char* text, uint32_t length) -> bool {
    if (used + length + 1u >= text_capacity) {
      return false;
    }
    if (length != 0u) {
      std::memcpy(out_text + used, text, length);
      used += length;
      out_text[used] = '\0';
    }
    return true;
  };

  uint32_t parts = 0u;
  for (const PartHideEntry& part : record.parts) {
    char head[48];
    const int head_len = std::snprintf(head, sizeof(head), "%08X %d %u", part.model_hash,
                                       part.sort_layer, static_cast<unsigned>(part.is_body_part));
    if (head_len <= 0 || !put(head, static_cast<uint32_t>(head_len))) {
      break;
    }
    if (part.is_opaque != 0u && !part.names_csv.empty()) {
      put(" ", 1u);
      put(part.names_csv.data(), static_cast<uint32_t>(part.names_csv.size()));
    }
    put("\n", 1u);
    ++parts;
  }
  return parts;
}

uint32_t refii_bridge_appearance_drain_dirty(RefiiAppearanceDirtyEvent* out_events,
                                             uint32_t max_events) {
  if (out_events == nullptr || max_events == 0u) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_dirty_lock);
  if (g_dirty_overflow) {
    g_dirty_overflow = false;
    g_dirty_masks.clear();
    g_dirty_order.clear();
    std::vector<uint32_t> tracked;
    {
      std::lock_guard<std::mutex> built_guard(g_built_lock);
      tracked.reserve(g_morph_parts.size());
      for (const auto& kv : g_morph_parts) {
        tracked.push_back(kv.first);
      }
      for (const auto& kv : g_part_hides) {
        if (g_morph_parts.find(kv.first) == g_morph_parts.end()) {
          tracked.push_back(kv.first);
        }
      }
    }
    uint32_t written = 0u;
    for (uint32_t entity : tracked) {
      if (written < max_events) {
        out_events[written++] = {entity, REFII_APPEARANCE_DIRTY_ALL};
      } else {
        g_dirty_masks[entity] = REFII_APPEARANCE_DIRTY_ALL;
        g_dirty_order.push_back(entity);
      }
    }
    return written;
  }

  const uint32_t available = static_cast<uint32_t>(g_dirty_order.size());
  const uint32_t count = available < max_events ? available : max_events;
  uint32_t written = 0u;
  for (uint32_t i = 0u; i < count; ++i) {
    const uint32_t entity = g_dirty_order[i];
    auto it = g_dirty_masks.find(entity);
    if (it != g_dirty_masks.end()) {
      out_events[written++] = {entity, it->second};
      g_dirty_masks.erase(it);
    }
  }
  if (count == available) {
    g_dirty_order.clear();
  } else {
    g_dirty_order.erase(g_dirty_order.begin(), g_dirty_order.begin() + count);
  }
  return written;
}

uint32_t refii_bridge_appearance_list_tracked_entities(uint32_t* out_entities,
                                                       uint32_t max_entities) {
  if (out_entities == nullptr || max_entities == 0u) {
    return 0u;
  }
  std::lock_guard<std::mutex> guard(g_built_lock);
  uint32_t written = 0u;
  for (const auto& kv : g_morph_parts) {
    if (written >= max_entities) {
      break;
    }
    out_entities[written++] = kv.first;
  }
  return written;
}

void refii_bridge_appearance_mark_dirty(uint32_t entity, uint32_t mask) {
  EnqueueDirty(entity, mask);
}

void refii_bridge_appearance_forget(uint32_t entity) {
  if (entity == 0u) {
    return;
  }
  ClearDirtyFor(entity);
  {
    std::lock_guard<std::mutex> guard(g_morph_lock);
    if (EntityParts* record = FindMorphs(entity); record != nullptr) {
      record->entity = 0u;
      for (PartEntry& part : record->parts) {
        part.count = 0u;
      }
      BumpNonZeroGen(record->generation);
    }
  }
  {
    std::lock_guard<std::mutex> guard(g_layer_lock);
    if (t_staging_active && t_staging.entity == entity) {
      t_staging_active = false;
      t_staging.used = 0u;
    }
    if (EntityLayers* record = FindLayers(entity); record != nullptr) {
      record->entity = 0u;
      record->used = 0u;
      BumpNonZeroGen(record->generation);
    }
  }
  {
    std::lock_guard<std::mutex> guard(g_built_lock);
    g_morph_parts.erase(entity);
    g_part_hides.erase(entity);
  }
}

void refii_bridge_appearance_clear_all(void) {
  g_clear_epoch.fetch_add(1ull, std::memory_order_acq_rel);
  {
    std::lock_guard<std::mutex> guard(g_dirty_lock);
    g_dirty_masks.clear();
    g_dirty_order.clear();
    g_dirty_overflow = false;
  }
  {
    std::lock_guard<std::mutex> guard(g_morph_lock);
    EntityParts* records = MorphRecords();
    for (uint32_t i = 0u; i < kMorphSlots; ++i) {
      if (records[i].entity != 0u) {
        records[i].entity = 0u;
        for (PartEntry& part : records[i].parts) {
          part.count = 0u;
        }
        BumpNonZeroGen(records[i].generation);
      }
    }
    g_morph_stamp = 0u;
  }
  {
    std::lock_guard<std::mutex> guard(g_layer_lock);
    t_staging_active = false;
    t_staging.used = 0u;
    EntityLayers* records = LayerRecords();
    for (uint32_t i = 0u; i < kLayerSlots; ++i) {
      if (records[i].entity != 0u || records[i].used != 0u) {
        records[i].entity = 0u;
        records[i].used = 0u;
        BumpNonZeroGen(records[i].generation);
      }
    }
  }
  {
    std::lock_guard<std::mutex> guard(g_built_lock);
    g_morph_parts.clear();
    g_part_hides.clear();
  }
}

}  // extern "C"
