#pragma once

// refii — shared per-slot seqlock write guard and open-addressed hash-table helpers.

#include <atomic>
#include <cstdint>

namespace refii::core {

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

  SeqWriteGuard(const SeqWriteGuard&) = delete;
  SeqWriteGuard& operator=(const SeqWriteGuard&) = delete;
};

template <uint32_t Slots, uint32_t Shift = 12u>
inline constexpr uint32_t OpenAddressSlotFor(uint32_t key) {
  static_assert((Slots & (Slots - 1u)) == 0u, "Slots must be a power of two");
  return ((key * 2654435761u) >> Shift) & (Slots - 1u);
}

}  // namespace refii::core
