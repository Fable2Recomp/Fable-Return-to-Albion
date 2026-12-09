// refii — the native text bus (core/refii_mod_bus.h): hard mods' handlers by event name, run by each
// title's bus over the table text Lua and Godot get. Compiled into every title's payload.

#include "core/refii_mod_bus.h"

#include <algorithm>
#include <atomic>
#include <charconv>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <string_view>
#include <vector>

#include <rex/logging.h>

namespace {

struct Subscription {
  std::string event;
  refii_mod_bus_fn fn;
  void* user;
  int32_t priority;
  int32_t kind;  // -1 until the title names it
};

struct HandlerRef {
  refii_mod_bus_fn fn;
  void* user;
};

struct Bus {
  std::mutex mutex;
  std::vector<Subscription> subscriptions;
  std::vector<std::pair<std::string, int32_t>> names;
};

/// Bitset of kinds 0..63 with at least one resolved subscriber; kinds >= 64 fall back via flag.
std::atomic<uint64_t> g_subscribed_kinds{0u};
std::atomic<bool> g_subscribed_high{false};

void RefreshSubscribedBitsLocked(const Bus& bus) {
  uint64_t mask = 0u;
  bool high = false;
  for (const Subscription& s : bus.subscriptions) {
    if (s.kind >= 0 && s.kind < 64) {
      mask |= (1ull << s.kind);
    } else if (s.kind >= 64) {
      high = true;
    }
  }
  g_subscribed_high.store(high, std::memory_order_release);
  g_subscribed_kinds.store(mask, std::memory_order_release);
}

/// Constructed on first use: subscriptions arrive from static initialisers in any order.
Bus& TheBus() {
  static Bus bus;
  return bus;
}

void Resolve(Bus& bus, Subscription& s) {
  for (const auto& name : bus.names) {
    if (name.first == s.event) {
      s.kind = name.second;
      return;
    }
  }
}

}  // namespace

extern "C" int32_t refii_mod_bus_subscribe(const char* event, refii_mod_bus_fn fn, void* user, int32_t priority) {
  if (event == nullptr || *event == 0 || fn == nullptr) {
    return 0;
  }
  Bus& bus = TheBus();
  std::lock_guard<std::mutex> lock(bus.mutex);
  Subscription s{event, fn, user, priority, -1};
  Resolve(bus, s);
  bus.subscriptions.push_back(std::move(s));
  std::stable_sort(bus.subscriptions.begin(), bus.subscriptions.end(),
                   [](const Subscription& a, const Subscription& b) { return a.priority > b.priority; });
  RefreshSubscribedBitsLocked(bus);
  return 1;
}

extern "C" void refii_mod_bus_name(const char* event, int32_t kind) {
  if (event == nullptr || *event == 0) {
    return;
  }
  Bus& bus = TheBus();
  std::lock_guard<std::mutex> lock(bus.mutex);
  bus.names.emplace_back(event, kind);
  bool changed = false;
  for (Subscription& s : bus.subscriptions) {
    if (s.kind < 0 && s.event == event) {
      s.kind = kind;
      changed = true;
    }
  }
  if (changed) {
    RefreshSubscribedBitsLocked(bus);
  }
}

extern "C" int32_t refii_mod_bus_wants(int32_t kind) {
  if (kind >= 0 && kind < 64) {
    return (g_subscribed_kinds.load(std::memory_order_acquire) & (1ull << kind)) != 0u ? 1 : 0;
  }
  if (!g_subscribed_high.load(std::memory_order_acquire)) {
    return 0;
  }
  Bus& bus = TheBus();
  std::lock_guard<std::mutex> lock(bus.mutex);
  for (const Subscription& s : bus.subscriptions) {
    if (s.kind == kind) {
      return 1;
    }
  }
  return 0;
}

extern "C" double refii_mod_bus_number(const char* fields, size_t length, const char* name) {
  if (fields == nullptr || name == nullptr) {
    return 0.0;
  }
  const std::string_view text(fields, length);
  const std::string_view name_sv(name);
  if (name_sv.empty()) {
    return 0.0;
  }
  size_t at = 0;
  while ((at = text.find(name_sv, at)) != std::string_view::npos) {
    const size_t eq = at + name_sv.size();
    if ((at == 0 || text[at - 1] == ',') && eq < text.size() && text[eq] == '=') {
      const char* const val_begin = text.data() + eq + 1;
      const char* const val_end = text.data() + text.size();
#if defined(_LIBCPP_VERSION)
      // libc++ has no usable floating-point from_chars here (deleted in the NDK's, unavailable
      // before macOS 26 in Apple's): parse this field alone.
      const char* const field_end = std::find(val_begin, val_end, ',');
      char field[64];
      const size_t field_len = std::min<size_t>(static_cast<size_t>(field_end - val_begin), sizeof(field) - 1);
      std::memcpy(field, val_begin, field_len);
      field[field_len] = '\0';
      return std::strtod(field, nullptr);
#else
      double out_val = 0.0;
      const auto [ptr, ec] = std::from_chars(val_begin, val_end, out_val);
      if (ec == std::errc{}) {
        return out_val;
      }
#endif
      if (val_end - val_begin < 64) {
        char buf[64];
        const size_t n = static_cast<size_t>(val_end - val_begin);
        std::memcpy(buf, val_begin, n);
        buf[n] = '\0';
        return std::strtod(buf, nullptr);
      }
      return 0.0;
    }
    at += name_sv.size();
  }
  return 0.0;
}

extern "C" int32_t refii_mod_bus_run(int32_t kind, const char* fields, size_t length, char* out, size_t capacity) {
  if (out == nullptr || capacity == 0u) {
    return 0;
  }
  out[0] = 0;
  if (refii_mod_bus_wants(kind) == 0) {
    return 0;
  }
  constexpr size_t kInlineCap = 32;
  HandlerRef stack_handlers[kInlineCap];
  size_t stack_count = 0;
  std::vector<HandlerRef> overflow_handlers;
  {
    Bus& bus = TheBus();
    std::lock_guard<std::mutex> lock(bus.mutex);
    for (const Subscription& s : bus.subscriptions) {
      if (s.kind == kind) {
        if (overflow_handlers.empty() && stack_count < kInlineCap) {
          stack_handlers[stack_count++] = HandlerRef{s.fn, s.user};
        } else {
          if (overflow_handlers.empty()) {
            overflow_handlers.assign(stack_handlers, stack_handlers + stack_count);
          }
          overflow_handlers.push_back(HandlerRef{s.fn, s.user});
        }
      }
    }
  }
  const HandlerRef* handlers = overflow_handlers.empty() ? stack_handlers : overflow_handlers.data();
  const size_t handler_count = overflow_handlers.empty() ? stack_count : overflow_handlers.size();
  size_t written = 0;
  for (size_t i = 0; i < handler_count; ++i) {
    char answer[512];
    const int32_t n = handlers[i].fn(kind, fields, length, answer, sizeof(answer) - 1u, handlers[i].user);
    if (n <= 0) {
      continue;
    }
    const size_t len = static_cast<size_t>(std::min<int32_t>(n, static_cast<int32_t>(sizeof(answer)) - 1));
    if (written > 0 && written + 1 < capacity) {
      out[written++] = ',';
    }
    const size_t copy_len = std::min(len, (capacity - 1u) - written);
    if (copy_len > 0) {
      std::memcpy(out + written, answer, copy_len);
      written += copy_len;
    }
    if (written >= capacity - 1u) {
      break;
    }
  }
  out[written] = 0;
  return static_cast<int32_t>(written);
}
