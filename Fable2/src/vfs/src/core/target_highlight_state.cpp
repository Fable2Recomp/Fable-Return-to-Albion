// refii — the targeting highlight colour the guest states, as SHARED STATE (P4.3 per-slot seqlocked).
//
// THIS FILE MUST BE IN librefii_vfs, NOT IN THE PPC HOOK SET: the PAYLOAD writes on the guest's
// thread and the HOST / step publisher reads.

#include <atomic>
#include <cstdint>

#include "core/payload_bridge_fable2.h"

namespace refii::vfs {
void ClearStatedAppearances();

namespace {

struct StatedHighlight {
  std::atomic<uint32_t> seq{0u};
  std::atomic<uint32_t> component{0u};
  std::atomic<uint32_t> rgba{0x000000FFu};
  std::atomic<uint32_t> sequence{0u};
};

struct SeqWriteGuard {
  std::atomic<uint32_t>& seq;
  uint32_t odd = 0u;
  explicit SeqWriteGuard(std::atomic<uint32_t>& s) : seq(s) {
    uint32_t cur = seq.load(std::memory_order_acquire);
    for (;;) {
      if ((cur & 1u) != 0u) {
        cur = seq.load(std::memory_order_acquire);
        continue;
      }
      if (seq.compare_exchange_weak(cur, cur + 1u, std::memory_order_acq_rel,
                                    std::memory_order_acquire)) {
        odd = cur + 1u;
        break;
      }
    }
  }
  ~SeqWriteGuard() { seq.store(odd + 1u, std::memory_order_release); }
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
  const uint32_t h = component * 2654435761u;
  return (h >> 12) & (kSlots - 1u);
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
        SeqWriteGuard guard(slot.seq);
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
      SeqWriteGuard guard(target->seq);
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
      SeqWriteGuard guard(slot.seq);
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

/// Resets the entire stated highlight cache on guest-thread region unload so stale tombstones cannot leak.
void ClearStatedHighlights() {
  for (uint32_t i = 0u; i < kSlots; ++i) {
    StatedHighlight& slot = g_highlights[i];
    if (slot.component.load(std::memory_order_relaxed) != kEmpty) {
      SeqWriteGuard guard(slot.seq);
      slot.rgba.store(kOffRgba, std::memory_order_relaxed);
      slot.sequence.store(0u, std::memory_order_relaxed);
      slot.component.store(kEmpty, std::memory_order_release);
    }
  }
  g_sequence.store(0u, std::memory_order_release);
}

}  // namespace refii::vfs

extern "C" {

void refii_bridge_note_highlight_colour(uint32_t component, uint32_t rgba) {
  refii::vfs::ClaimAndStore(component, rgba);
}

void refii_bridge_note_highlight_target(void) {}

uint32_t refii_bridge_fable2_stated_highlight_for(uint32_t component) {
  return refii::vfs::StatedHighlightFor(component);
}

void refii_bridge_fable2_clear_appearance_and_highlights(void) {
  refii::vfs::ClearStatedAppearances();
  refii::vfs::ClearStatedHighlights();
}

}  // extern "C"
