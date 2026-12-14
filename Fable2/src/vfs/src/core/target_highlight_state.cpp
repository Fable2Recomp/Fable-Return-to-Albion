// refii — the targeting highlight colour the guest states, as SHARED STATE (P4.3 per-slot seqlocked).
//
// THIS FILE MUST BE IN librefii_vfs, NOT IN THE PPC HOOK SET: the PAYLOAD writes on the guest's
// thread and the HOST / step publisher reads.

#include <array>
#include <atomic>
#include <cstdint>
#include <mutex>

#include "core/payload_bridge_fable2.h"
#include "core/seqlock_table.h"

namespace refii::vfs {
void CompactStatedAppearances();

namespace {

struct StatedHighlight {
  std::atomic<uint32_t> seq{0u};
  std::atomic<uint32_t> component{0u};
  std::atomic<uint32_t> rgba{0x000000FFu};
  std::atomic<uint32_t> sequence{0u};
};

constexpr uint32_t kEmpty = 0u;
constexpr uint32_t kGone = 1u;
constexpr uint32_t kOffRgba = 0x000000FFu;

/// Sized well above a whole region's targetable population; open addressed with OFF/LRU eviction.
constexpr uint32_t kSlots = 1024u;
constexpr uint32_t kProbes = 16u;

StatedHighlight g_highlights[kSlots];
std::atomic<uint32_t> g_sequence{0u};

uint32_t SlotFor(uint32_t component) {
  return refii::core::OpenAddressSlotFor<kSlots, 12u>(component);
}

void ClaimAndStore(uint32_t component, uint32_t rgba) {
  if (component <= kGone) {
    return;
  }

  const uint32_t start = SlotFor(component);
  for (uint32_t attempt = 0u; attempt < 2u; ++attempt) {
    StatedHighlight* first_free = nullptr;
    uint32_t first_free_held = kEmpty;
    StatedHighlight* best_off = nullptr;
    uint32_t best_off_held = 0u;
    uint32_t best_off_seq = UINT32_MAX;
    StatedHighlight* best_lru = nullptr;
    uint32_t best_lru_held = 0u;
    uint32_t best_lru_seq = UINT32_MAX;

    for (uint32_t probe = 0u; probe < kProbes; ++probe) {
      StatedHighlight& slot = g_highlights[(start + probe) & (kSlots - 1u)];
      const uint32_t held = slot.component.load(std::memory_order_acquire);
      if (held == component) {
        refii::core::SeqWriteGuard guard(slot.seq);
        if (slot.component.load(std::memory_order_relaxed) == component) {
          slot.rgba.store(rgba, std::memory_order_relaxed);
          slot.sequence.store(g_sequence.fetch_add(1u, std::memory_order_relaxed) + 1u,
                              std::memory_order_release);
          return;
        }
      }

      if (held == kEmpty || held == kGone) {
        if (first_free == nullptr) {
          first_free = &slot;
          first_free_held = held;
        }
        if (held == kEmpty) {
          break;
        }
        continue;
      }

      const uint32_t seq = slot.sequence.load(std::memory_order_relaxed);
      const uint32_t cur_rgba = slot.rgba.load(std::memory_order_relaxed);
      if (cur_rgba == kOffRgba) {
        if (best_off == nullptr || seq < best_off_seq) {
          best_off = &slot;
          best_off_held = held;
          best_off_seq = seq;
        }
      } else if (best_lru == nullptr || seq < best_lru_seq) {
        best_lru = &slot;
        best_lru_held = held;
        best_lru_seq = seq;
      }
    }

    StatedHighlight* target =
        first_free != nullptr ? first_free : (best_off != nullptr ? best_off : best_lru);
    uint32_t expected =
        first_free != nullptr ? first_free_held : (best_off != nullptr ? best_off_held : best_lru_held);
    if (target != nullptr) {
      refii::core::SeqWriteGuard guard(target->seq);
      if (target->component.load(std::memory_order_relaxed) == expected) {
        target->rgba.store(rgba, std::memory_order_relaxed);
        target->sequence.store(g_sequence.fetch_add(1u, std::memory_order_relaxed) + 1u,
                              std::memory_order_relaxed);
        target->component.store(component, std::memory_order_release);
        return;
      }
    }
  }
}

}  // namespace

/// The colour the guest last stated for one renderable component, or 0 when it never stated one.
uint32_t StatedHighlightFor(uint32_t component) {
  if (component <= kGone) {
    return 0u;
  }

  const uint32_t start = SlotFor(component);
  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    StatedHighlight& slot = g_highlights[(start + probe) & (kSlots - 1u)];
    for (;;) {
      const uint32_t s1 = slot.seq.load(std::memory_order_acquire);
      if ((s1 & 1u) != 0u) {
        continue;
      }
      const uint32_t held = slot.component.load(std::memory_order_relaxed);
      if (held == component) {
        const uint32_t rgba = slot.rgba.load(std::memory_order_relaxed);
        std::atomic_thread_fence(std::memory_order_acquire);
        if (slot.seq.load(std::memory_order_relaxed) == s1) {
          return rgba;
        }
        continue;
      }
      if (held == kEmpty) {
        std::atomic_thread_fence(std::memory_order_acquire);
        if (slot.seq.load(std::memory_order_relaxed) == s1) {
          return 0u;
        }
        continue;
      }
      break;
    }
  }

  return 0u;
}

/// Drops any stated highlight for a destroyed or newly constructed CECGraphicAppearance address.
void ForgetStatedHighlight(uint32_t component) {
  if (component <= kGone) {
    return;
  }

  const uint32_t start = SlotFor(component);
  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    StatedHighlight& slot = g_highlights[(start + probe) & (kSlots - 1u)];
    const uint32_t held = slot.component.load(std::memory_order_acquire);
    if (held == component) {
      refii::core::SeqWriteGuard guard(slot.seq);
      if (slot.component.load(std::memory_order_relaxed) == component) {
        slot.rgba.store(kOffRgba, std::memory_order_relaxed);
        slot.sequence.store(0u, std::memory_order_relaxed);
        slot.component.store(kGone, std::memory_order_release);
      }
      return;
    }

    if (held == kEmpty) {
      return;
    }
  }
}

namespace {

/// WHO TARGETS WHAT: one row per thing some player targets, as the setter left its two bytes.
/// Rows go when the setter leaves neither set; a thing destroyed while targeted keeps its row
/// until the table needs the room, which is harmless — the highlight and the "Interact" icon are
/// raised only through the setter, so a reused address is restated before either shows.
struct TargetedRow {
  uint32_t thing = 0u;
  uint8_t mask = 0u;
  bool interact = false;
};

constexpr int32_t kTargetedRows = 64;
std::mutex g_targeted_mutex;
std::array<TargetedRow, kTargetedRows> g_targeted{};
int32_t g_targeted_count = 0;

}  // namespace

/// Resets the entire stated highlight cache on guest-thread region unload so stale tombstones cannot leak.
void ClearStatedHighlights() {
  for (uint32_t i = 0u; i < kSlots; ++i) {
    StatedHighlight& slot = g_highlights[i];
    if (slot.component.load(std::memory_order_relaxed) != kEmpty) {
      refii::core::SeqWriteGuard guard(slot.seq);
      slot.rgba.store(kOffRgba, std::memory_order_relaxed);
      slot.sequence.store(0u, std::memory_order_relaxed);
      slot.component.store(kEmpty, std::memory_order_release);
    }
  }
  g_sequence.store(0u, std::memory_order_release);
  {
    std::lock_guard<std::mutex> lock(g_targeted_mutex);
    g_targeted_count = 0;
  }
}
}  // namespace refii::vfs

extern "C" {

void refii_bridge_note_highlight_colour(uint32_t component, uint32_t rgba) {
  refii::vfs::ClaimAndStore(component, rgba);
}

uint32_t refii_bridge_fable2_stated_highlight_for(uint32_t component) {
  return refii::vfs::StatedHighlightFor(component);
}

void refii_bridge_fable2_clear_appearance_and_highlights(void) {
  refii::vfs::CompactStatedAppearances();
  refii::vfs::ClearStatedHighlights();
}

void refii_bridge_note_targeted_by(uint32_t thing, uint32_t mask, int32_t interact) {
  using refii::vfs::g_targeted;
  using refii::vfs::g_targeted_count;
  if (thing == 0u) {
    return;
  }
  std::lock_guard<std::mutex> lock(refii::vfs::g_targeted_mutex);
  int32_t at = 0;
  while (at < g_targeted_count && g_targeted[static_cast<std::size_t>(at)].thing != thing) {
    ++at;
  }
  if ((mask & 3u) == 0u) {
    if (at < g_targeted_count) {
      g_targeted[static_cast<std::size_t>(at)] = g_targeted[static_cast<std::size_t>(--g_targeted_count)];
    }
    return;
  }
  if (at == g_targeted_count) {
    if (g_targeted_count == refii::vfs::kTargetedRows) {
      // Full: the oldest row gives way (rows are appended, so it is the first).
      for (int32_t i = 1; i < g_targeted_count; ++i) {
        g_targeted[static_cast<std::size_t>(i - 1)] = g_targeted[static_cast<std::size_t>(i)];
      }
      at = --g_targeted_count;
    }
    ++g_targeted_count;
  }
  g_targeted[static_cast<std::size_t>(at)] = {thing, static_cast<uint8_t>(mask & 3u), interact != 0};
}

int32_t refii_bridge_targeted_by(uint32_t* out_pairs, int32_t capacity_pairs, int32_t interact_only) {
  if (out_pairs == nullptr || capacity_pairs <= 0) {
    return 0;
  }
  std::lock_guard<std::mutex> lock(refii::vfs::g_targeted_mutex);
  int32_t written = 0;
  for (int32_t i = 0; i < refii::vfs::g_targeted_count && written < capacity_pairs; ++i) {
    const refii::vfs::TargetedRow& row = refii::vfs::g_targeted[static_cast<std::size_t>(i)];
    if (interact_only != 0 && !row.interact) {
      continue;
    }
    out_pairs[written * 2] = row.thing;
    out_pairs[written * 2 + 1] = row.mask;
    ++written;
  }
  return written;
}
}  // extern "C"
