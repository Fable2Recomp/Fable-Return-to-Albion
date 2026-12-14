// refii — each renderable's stated APPEARANCE, as SHARED STATE (P4.3 per-slot seqlocked).
//
// In librefii_vfs, not the PPC hook set, for the reason target_highlight_state.cpp gives: the
// PAYLOAD writes (Fable2/src/vfs/src/hooks/entity_appearance.cpp, on the guest's thread) and the HOST reads
// (the guest-step / host entity queries).
//
// One entry per CECGraphicAppearance (component 3) whose appearance was ever stated away from
// the constructor's: alpha +112, camera alpha +116, scale +108, tint +80..95, saturation mask
// +196, drawable +197, the definition's DisableAlphaDepthWrites +192.

#include <atomic>
#include <cstdint>
#include <vector>

#include "core/payload_bridge_fable2.h"
#include "core/seqlock_table.h"

namespace refii::vfs {
void ForgetStatedHighlight(uint32_t component);

namespace {

constexpr uint32_t kEmpty = 0u;
constexpr uint32_t kGone = 1u;  // a destroyed component; probes continue past it

struct StatedAppearance {
  std::atomic<uint32_t> seq{0u};
  std::atomic<uint32_t> component{kEmpty};
  std::atomic<uint32_t> words[kAppearanceWords] = {};
};

/// Corpses (capped at 48 by the detritus culler), hidden carry slots, faders: well under this.
constexpr uint32_t kSlots = 8192u;
constexpr uint32_t kProbes = 32u;

StatedAppearance g_appearances[kSlots];

/// A bit per first-probe slot ever claimed, so an unknown renderable's lookup costs one read of this
/// rather than probing 32 cache lines.
std::atomic<uint64_t> g_probed[kSlots / 64u] = {};

uint32_t SlotFor(uint32_t component) {
  return refii::core::OpenAddressSlotFor<kSlots, 12u>(component);
}

StatedAppearance* Find(uint32_t component) {
  const uint32_t start = SlotFor(component);
  if (((g_probed[start / 64u].load(std::memory_order_acquire) >> (start % 64u)) & 1u) == 0u) {
    return nullptr;
  }

  for (uint32_t probe = 0u; probe < kProbes; ++probe) {
    StatedAppearance& slot = g_appearances[(start + probe) & (kSlots - 1u)];
    const uint32_t held = slot.component.load(std::memory_order_acquire);
    if (held == component) {
      return &slot;
    }

    if (held == kEmpty) {
      return nullptr;
    }
  }

  return nullptr;
}

bool IsConstructed(const uint32_t* words) {
  constexpr uint32_t kOne = 0x3F800000u;
  for (uint32_t i = 0u; i < kAppearanceFlags; ++i) {
    if (words[i] != kOne) {
      return false;
    }
  }
  return words[kAppearanceFlags] == kAppearanceDrawable;
}

}  // namespace

/// Fills `out` with what the guest last stated for one renderable; false when it never stated
/// anything but the constructor's values, which the caller then assumes.
bool StatedAppearanceFor(uint32_t component, uint32_t* out) {
  if (component <= kGone) {
    return false;
  }

  const StatedAppearance* slot = Find(component);
  if (slot == nullptr) {
    return false;
  }

  for (;;) {
    const uint32_t s1 = slot->seq.load(std::memory_order_acquire);
    if ((s1 & 1u) != 0u) {
      continue;
    }
    if (slot->component.load(std::memory_order_relaxed) != component) {
      return false;
    }
    for (uint32_t i = 0u; i < kAppearanceWords; ++i) {
      out[i] = slot->words[i].load(std::memory_order_relaxed);
    }
    std::atomic_thread_fence(std::memory_order_acquire);
    if (slot->seq.load(std::memory_order_relaxed) == s1) {
      return true;
    }
  }
}

/// Drops the destroyed components' tombstones at a level unload (guest thread), keeping every live
/// component's statement: an entity that survives the unload keeps its CECGraphicAppearance untouched
/// (the entity manager's unload destroys only entities flagged +0x90 bit 3, TU1 `823647E0 rlwinm
/// r10,r11,0,28,28 / 823647EC bl lhEntity_Destroy`, disc 0x8235FE80 / 0x8235FE8C, and calls the
/// component's vf13, a nullsub for component 3), so nothing restates it. The live entries are
/// re-inserted into the emptied table; a host read during the rebuild sees the constructor's look.
void CompactStatedAppearances() {
  struct Kept {
    uint32_t component;
    uint32_t words[kAppearanceWords];
  };
  std::vector<Kept> kept;
  for (uint32_t i = 0u; i < kSlots; ++i) {
    StatedAppearance& slot = g_appearances[i];
    const uint32_t component = slot.component.load(std::memory_order_relaxed);
    if (component > kGone) {
      Kept entry{component, {}};
      for (uint32_t w = 0u; w < kAppearanceWords; ++w) {
        entry.words[w] = slot.words[w].load(std::memory_order_relaxed);
      }
      kept.push_back(entry);
    }
  }
  for (uint32_t i = 0u; i < kSlots; ++i) {
    StatedAppearance& slot = g_appearances[i];
    if (slot.component.load(std::memory_order_relaxed) != kEmpty) {
      refii::core::SeqWriteGuard guard(slot.seq);
      for (uint32_t w = 0u; w < kAppearanceWords; ++w) {
        slot.words[w].store(0u, std::memory_order_relaxed);
      }
      slot.component.store(kEmpty, std::memory_order_release);
    }
  }
  for (uint32_t i = 0u; i < kSlots / 64u; ++i) {
    g_probed[i].store(0ull, std::memory_order_release);
  }
  for (const Kept& entry : kept) {
    refii_bridge_note_appearance(entry.component, entry.words);
  }
}

}  // namespace refii::vfs

extern "C" {

void refii_bridge_note_appearance(uint32_t component, const uint32_t* words) {
  if (component <= refii::vfs::kGone || words == nullptr) {
    return;
  }

  if (refii::vfs::StatedAppearance* existing = refii::vfs::Find(component); existing != nullptr) {
    refii::core::SeqWriteGuard guard(existing->seq);
    if (existing->component.load(std::memory_order_relaxed) == component) {
      for (uint32_t i = 0u; i < kAppearanceWords; ++i) {
        existing->words[i].store(words[i], std::memory_order_relaxed);
      }
      return;
    }
  }

  if (refii::vfs::IsConstructed(words)) {
    return;
  }

  const uint32_t start = refii::vfs::SlotFor(component);
  refii::vfs::g_probed[start / 64u].fetch_or(uint64_t{1} << (start % 64u),
                                             std::memory_order_acq_rel);
  for (uint32_t probe = 0u; probe < refii::vfs::kProbes; ++probe) {
    refii::vfs::StatedAppearance& slot =
        refii::vfs::g_appearances[(start + probe) & (refii::vfs::kSlots - 1u)];
    const uint32_t held = slot.component.load(std::memory_order_acquire);
    if (held == refii::vfs::kEmpty || held == refii::vfs::kGone || held == component) {
      refii::core::SeqWriteGuard guard(slot.seq);
      const uint32_t recheck = slot.component.load(std::memory_order_relaxed);
      if (recheck == refii::vfs::kEmpty || recheck == refii::vfs::kGone || recheck == component) {
        for (uint32_t i = 0u; i < kAppearanceWords; ++i) {
          slot.words[i].store(words[i], std::memory_order_relaxed);
        }
        slot.component.store(component, std::memory_order_release);
        return;
      }
    }
  }
}

void refii_bridge_forget_appearance(uint32_t component) {
  if (refii::vfs::StatedAppearance* slot = refii::vfs::Find(component); slot != nullptr) {
    refii::core::SeqWriteGuard guard(slot->seq);
    if (slot->component.load(std::memory_order_relaxed) == component) {
      slot->component.store(refii::vfs::kGone, std::memory_order_release);
    }
  }
  refii::vfs::ForgetStatedHighlight(component);
}

int32_t refii_bridge_fable2_stated_appearance_for(uint32_t component, uint32_t* out_words) {
  if (out_words == nullptr) {
    return 0;
  }
  return refii::vfs::StatedAppearanceFor(component, out_words) ? 1 : 0;
}

}  // extern "C"
