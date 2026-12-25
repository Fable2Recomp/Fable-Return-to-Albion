/**
 * @file        ppc/function.h
 * @brief       Typed calls between host C++ and recompiled PPC code, export registry
 *
 * @copyright   Copyright (c) 2026 The Return to Albion contributors
 *              All rights reserved.
 *
 * @license     BSD 3-Clause License
 *              See LICENSE file in the project root for full license text.
 */

#pragma once

#include <algorithm>
#include <array>
#include <atomic>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <tuple>
#include <type_traits>
#include <utility>
#include <vector>

#include <rex/logging.h>
#include <rex/ppc/context.h>
#include <rex/system/kernel_state.h>
#include <rex/system/thread_state.h>
#include <rex/system/xmemory.h>
#include <rex/types.h>

// Longest loaded image name (ExLoadedImageName), terminator included.
inline constexpr size_t kExLoadedImageNameSize = 256;

namespace rex::ppc {

/// True for the types passed in floating point registers.
template <typename T>
inline constexpr bool is_precise_v = std::is_same_v<T, float> || std::is_same_v<T, double>;

//=============================================================================
// Calling Convention
//=============================================================================

namespace detail {

/// Whether a floating point argument also uses up the integer slot of its
/// position. The Xbox 360 compiler does this, so `true` is the console's rule.
/// `false` counts the two kinds separately, as this SDK always has. They differ
/// only for a signature with an integer argument after a floating point one;
/// VdSetDisplayModeOverride is the only such export.
inline constexpr bool kFloatArgumentsUseIntegerSlots = false;

inline constexpr std::array kIntegerRegisters = {
    &PPCContext::r3, &PPCContext::r4, &PPCContext::r5, &PPCContext::r6,
    &PPCContext::r7, &PPCContext::r8, &PPCContext::r9, &PPCContext::r10,
};

inline constexpr std::array kFloatRegisters = {
    &PPCContext::f1,  &PPCContext::f2,  &PPCContext::f3,  &PPCContext::f4, &PPCContext::f5,
    &PPCContext::f6,  &PPCContext::f7,  &PPCContext::f8,  &PPCContext::f9, &PPCContext::f10,
    &PPCContext::f11, &PPCContext::f12, &PPCContext::f13,
};

// Integer slots past the last register live in the caller's frame, one 8-byte
// cell each. Only the low (second) word of a cell is used.
inline constexpr uint32_t kStackCellsOffset = 0x50;
inline constexpr uint32_t kStackCellSize = 8;

/// Where each argument of a signature goes: an index into the integer slots or
/// into kFloatRegisters, depending on the argument's type.
template <size_t N>
struct ArgumentLayout {
  std::array<size_t, N> slot{};
  size_t integer_slots = 0;
  size_t float_slots = 0;
};

template <typename... Args>
consteval auto LayOutArguments() {
  constexpr std::array<bool, sizeof...(Args)> is_float = {is_precise_v<Args>...};
  ArgumentLayout<sizeof...(Args)> layout;
  for (size_t i = 0; i < is_float.size(); ++i) {
    layout.slot[i] = is_float[i] ? layout.float_slots++ : layout.integer_slots++;
    if (kFloatArgumentsUseIntegerSlots) {
      layout.integer_slots = i + 1;
    }
  }
  return layout;
}

template <typename... Args>
inline constexpr auto kLayout = LayOutArguments<Args...>();

/// Frame for a call into guest code: linkage area plus at least four stack
/// cells (0x70 bytes), more when the arguments need it, 16-byte aligned.
template <typename... Args>
consteval uint32_t FrameSize() {
  const size_t used = std::max(kLayout<Args...>.integer_slots, kIntegerRegisters.size() + 4);
  const size_t cells = used - kIntegerRegisters.size();
  return static_cast<uint32_t>((kStackCellsOffset + cells * kStackCellSize + 15) & ~size_t{15});
}

}  // namespace detail

/// Access to integer argument slots by number: r3-r10, then the stack.
struct ArgTranslator {
  /// Low 32 bits of the slot, zero-extended.
  static uint64_t GetIntegerArgumentValue(const PPCContext& ctx, uint8_t* base, size_t index) {
    return index < detail::kIntegerRegisters.size() ? (ctx.*detail::kIntegerRegisters[index]).u32
                                                    : StackWord(ctx, base, index).get();
  }

  /// All 64 bits go to a register, the low 32 bits to the stack.
  static void SetIntegerArgumentValue(PPCContext& ctx, uint8_t* base, size_t index,
                                      uint64_t value) {
    if (index < detail::kIntegerRegisters.size()) {
      (ctx.*detail::kIntegerRegisters[index]).u64 = value;
    } else {
      StackWord(ctx, base, index) = static_cast<uint32_t>(value);
    }
  }

 private:
  static be_u32& StackWord(const PPCContext& ctx, uint8_t* base, size_t index) {
    const auto cell = static_cast<uint32_t>(index - detail::kIntegerRegisters.size());
    const uint32_t offset = detail::kStackCellsOffset + cell * detail::kStackCellSize + 4;
    return *rex::memory::GuestPtr<be_u32*>(base, ctx.r1.u32 + offset);
  }
};

//=============================================================================
// Value Conversion
//=============================================================================

namespace detail {

/// Converts a guest integer to T. Pointers are 32-bit guest addresses, with 0
/// as null.
template <typename T>
T FromGuest(uint64_t value, [[maybe_unused]] uint8_t* base) {
  const auto address = static_cast<uint32_t>(value);
  if constexpr (std::is_pointer_v<T>) {
    return address ? rex::memory::GuestPtr<T>(base, address) : nullptr;
  } else if constexpr (is_mapped_ptr_v<T>) {
    using Pointer = decltype(std::declval<T>().host_address());
    return T(FromGuest<Pointer>(address, base), address);
  } else {
    return static_cast<T>(value);
  }
}

/// Converts a host value to a guest integer: signed types sign-extend, pointers
/// become guest addresses.
template <typename T>
uint64_t ToGuest(T value, [[maybe_unused]] uint8_t* base) {
  if constexpr (std::is_null_pointer_v<T>) {
    return 0;
  } else if constexpr (std::is_pointer_v<T>) {
    const auto offset = reinterpret_cast<uintptr_t>(value) - reinterpret_cast<uintptr_t>(base);
    return value ? static_cast<uint32_t>(offset) : 0;
  } else {
    return static_cast<uint64_t>(value);
  }
}

template <typename T, size_t kSlot>
T ReadArgument(const PPCContext& ctx, uint8_t* base) {
  if constexpr (is_precise_v<T>) {
    static_assert(kSlot < kFloatRegisters.size(), "at most 13 floating point arguments");
    return static_cast<T>((ctx.*kFloatRegisters[kSlot]).f64);
  } else {
    // 64-bit parameters get 32 bits too: size_t is one of them, and the guest
    // leaves rubbish above a 32-bit size.
    return FromGuest<T>(ArgTranslator::GetIntegerArgumentValue(ctx, base, kSlot), base);
  }
}

template <size_t kSlot, typename T>
void WriteArgument(PPCContext& ctx, uint8_t* base, T value) {
  if constexpr (is_precise_v<T>) {
    static_assert(kSlot < kFloatRegisters.size(), "at most 13 floating point arguments");
    (ctx.*kFloatRegisters[kSlot]).f64 = value;
  } else {
    ArgTranslator::SetIntegerArgumentValue(ctx, base, kSlot, ToGuest(value, base));
  }
}

template <auto kHost, typename R, typename... Args>
void CallHost(PPCContext& ctx, uint8_t* base, R (*)(Args...)) {
  const auto call = [&]<size_t... I>(std::index_sequence<I...>) -> R {
    return kHost(ReadArgument<Args, kLayout<Args...>.slot[I]>(ctx, base)...);
  };
  if constexpr (std::is_void_v<R>) {
    call(std::index_sequence_for<Args...>{});
  } else {
    const R result = call(std::index_sequence_for<Args...>{});
    std::atomic_signal_fence(std::memory_order_seq_cst);
    if constexpr (is_precise_v<R>) {
      ctx.f1.f64 = result;
    } else {
      ctx.r3.u64 = ToGuest(result, base);
    }
  }
}

}  // namespace detail

//=============================================================================
// Guest Calls Host
//=============================================================================

/// A PPCFunc that calls the host function kHost with arguments taken from the
/// guest registers and stack, and returns its result to the guest.
///
/// Never inlined: hooks declare their context __restrict, yet the host function
/// can reach the same context through the thread state. A separate function
/// without that promise keeps the compiler from reusing register values it read
/// before the call.
template <auto kHost>
[[gnu::noinline]] void HostToGuestFunction(PPCContext& ctx, uint8_t* base) {
  detail::CallHost<kHost>(ctx, base, kHost);
}

//=============================================================================
// Host Calls Guest
//=============================================================================

/// Places the values of a tuple where a guest function expects its arguments.
template <typename... Args>
void _translate_args_to_guest(PPCContext& ctx, uint8_t* base, const std::tuple<Args...>& args) {
  [&]<size_t... I>(std::index_sequence<I...>) {
    (detail::WriteArgument<detail::kLayout<Args...>.slot[I]>(ctx, base, std::get<I>(args)), ...);
  }(std::index_sequence_for<Args...>{});
}

/// Calls a guest function on the current thread with a context of its own; only
/// fpscr is carried back. Without a bound thread or guest memory nothing is
/// called and the result is zero.
template <typename R, typename Callee, typename... Args>
  requires std::invocable<Callee&, PPCContext&, uint8_t*>
R GuestToHostFunction(Callee&& callee, Args... args) {
  auto* thread = rex::runtime::ThreadState::Get();
  auto* kernel = rex::system::kernel_state();
  auto* memory = kernel ? kernel->memory() : nullptr;
  if (!thread || !memory) {
    return R();
  }
  PPCContext& caller = *thread->context();
  uint8_t* base = memory->virtual_membase();

  PPCContext ctx{};
  ctx.r1 = caller.r1;
  ctx.r1.u32 -= detail::FrameSize<Args...>();
  ctx.r13 = caller.r13;
  ctx.fpscr = caller.fpscr;
  _translate_args_to_guest(ctx, base, std::tuple<Args...>(args...));

  callee(ctx, base);
  caller.fpscr = ctx.fpscr;

  if constexpr (is_precise_v<R>) {
    return static_cast<R>(ctx.f1.f64);
  } else if constexpr (!std::is_void_v<R>) {
    return detail::FromGuest<R>(ctx.r3.u64, base);
  }
}

//=============================================================================
// Export Registry
//=============================================================================

/// Every registered export, in registration order. Filled during static
/// initialization and only read afterwards, so it has no lock.
inline std::vector<std::pair<const char*, PPCFunc*>>& GetPPCFuncRegistry() {
  static std::vector<std::pair<const char*, PPCFunc*>> registry;
  return registry;
}

/// The first export registered under this name, or null.
inline PPCFunc* FindPPCFuncByName(const char* name) {
  for (const auto& [registered, func] : GetPPCFuncRegistry()) {
    if (std::strcmp(registered, name) == 0) {
      return func;
    }
  }
  return nullptr;
}

namespace detail {

/// Registers an export when constructed; `name` must outlive the program's use
/// of the registry.
struct PPCFuncRegistrar {
  PPCFuncRegistrar(const char* name, PPCFunc* func) {
    GetPPCFuncRegistry().emplace_back(name, func);
  }
};

}  // namespace detail

}  // namespace rex::ppc
