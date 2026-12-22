#pragma once
// THE HOST'S LOOK AT A LOAD. A title asks its preload gate ONCE at the end of a level change and
// goes on when the answer is 0. The answer is the host's hold, which the host's main thread puts
// up when it sees the load. Where the guest runs on a thread of its own (Android), the main thread
// can be busy for seconds, above all on a first launch, and the one ask then came before the look:
// the guest left its loading screen and played its opening under a level still being built.
//
// So an ask is not answered 0 until the host has looked since. A host that never looks (the
// desktop, which steps the guest on its main thread and cannot look while the guest waits) is
// answered as before.
#include <cstdint>
#include <mutex>

namespace refii::world_look {

// Looks that must end after an ask: the first may have begun before it, or read a cached level
// change; the second may only take the old region down; the third puts the hold up.
constexpr uint32_t kLooksNeeded = 3u;
// The guest is never held longer than this for a look, whatever became of the main thread.
constexpr int64_t kLookLimitNs = 30'000'000'000;
// An ask this soon after a 0 is the same asker polling, not a new load.
constexpr int64_t kSameAskerNs = 250'000'000;

class Gate {
 public:
  // The host has looked for a load, or (looking false) will not look again. True when an ask is
  // waiting, so the host can drop what it read before that ask.
  bool Look(bool looking) {
    std::lock_guard lock(mutex_);
    looking_ = looking;
    if (!looking) {
      waiting_ = false;
      return false;
    }
    ++looks_;
    return waiting_;
  }

  // Whether the guest must wait: the host is building, or has not looked since the guest asked.
  bool Holds(bool host_building, int64_t now_ns) {
    std::lock_guard lock(mutex_);
    if (!looking_) {
      return host_building;
    }
    if (!waiting_) {
      if (!host_building && answered_ && now_ns - answered_ns_ < kSameAskerNs) {
        answered_ns_ = now_ns;
        return false;
      }
      waiting_ = true;
      asked_looks_ = looks_;
      asked_ns_ = now_ns;
    }
    if (host_building) {
      // The hold is up, so the host has seen the load: when it comes down the guest goes on.
      asked_looks_ = looks_ - kLooksNeeded;
      return true;
    }
    // Unsigned, so the count may wrap.
    if (looks_ - asked_looks_ < kLooksNeeded && now_ns - asked_ns_ < kLookLimitNs) {
      return true;
    }
    waiting_ = false;
    answered_ = true;
    answered_ns_ = now_ns;
    return false;
  }

 private:
  std::mutex mutex_;
  bool looking_ = false;
  bool waiting_ = false;
  bool answered_ = false;
  uint32_t looks_ = 0u;
  uint32_t asked_looks_ = 0u;
  int64_t asked_ns_ = 0;
  int64_t answered_ns_ = 0;
};

}  // namespace refii::world_look
