// refii — the payload/host C ABI for the ReXGlue runtime entries the payload calls.
//
// Same contract as core/payload_bridge.h: C linkage, explicit-width scalars, nothing owned
// crossing. Objects are passed as opaque void* — the host casts them back to the rex type
// it already owns, so no rex layout is duplicated here.

#pragma once

#include <stddef.h>
#include <stdint.h>

extern "C" {

uint64_t refii_bridge_rex_query_guest_tick_count(void);

/// The guest's time base, owned by the host.
///
/// The in-game loop runs its own wall-clock accumulator on `mftb` and discards the backlog when
/// it falls behind (0x82276FA4) rather than catching up.
///
/// Modes: 0 off (real clock), 1 paced (cap the advance between reads on a thread), 2 driven
/// (time advances only when the host grants steps, so the guest's rate is Godot's and its
/// stepping is deterministic, as lockstep multiplayer requires).
void refii_bridge_rex_set_time_base_mode(int mode);
int refii_bridge_rex_time_base_mode(void);

/// Grants the guest `steps` high-frequency steps of time. Driven mode only.
void refii_bridge_rex_advance_time_base(uint32_t steps);

/// Signals that the guest's 30 Hz high-frequency step completed, allowing the next queued
/// driven-mode step to advance the virtual clock without triggering a multi-step re-base drop.
void refii_bridge_rex_note_guest_step(void);

/// Freezes or unfreezes the driven time base for an intentional host hold (pause, load cover)
/// so the grant-silence watchdog does not resume real-rate guest stepping.
void refii_bridge_rex_set_time_base_frozen(int frozen);

/// Driven mode, this thread only: while on, clock reads answer the virtual tick plus the real
/// time since the slice began, so a guest loop bounded by "now + N ms" runs N real
/// milliseconds instead of until the next grant. Off restores the frozen tick.
void refii_bridge_rex_time_base_real_slice(int on);

/// `capped` reads held back in paced mode, `granted` steps handed over in driven mode, and
/// `watchdog` lapses where no grant arrived and time resumed on its own (the host is not
/// stepping). The high 32 bits of each carry, respectively: dropped grants, the permille of
/// clock reads that took the lock, and the pending-step backlog.
void refii_bridge_rex_time_base_stats(uint64_t* out_capped, uint64_t* out_granted,
                                      uint64_t* out_watchdog);
void* refii_bridge_rex_resolve_indirect_function(uint32_t guest_address);
/// Whether a guest address is a known function (the dispatcher's own table). The resolver above
/// never fails: an unknown address resolves to a trap that ends the process.
int32_t refii_bridge_rex_has_function(uint32_t guest_address);

/// Gives `host_function` (a PPCFunc: void(PPCContext&, uint8_t*)) a GUEST address the guest can
/// call through its function table — what a Lua C function registered into the game VM needs.
/// `caller_address` is any address inside the game module (the thunk is allocated from that
/// module's pool). 0 when the pool is exhausted.
uint32_t refii_bridge_rex_allocate_thunk(void* host_function, uint32_t caller_address);
void refii_bridge_rex_increment_counter(uint32_t counter_id, int64_t delta);

uint32_t refii_bridge_rex_system_heap_alloc(void* memory, uint32_t size, uint32_t alignment,
                                            uint32_t flags);
void refii_bridge_rex_system_heap_free(void* memory, uint32_t address,
                                       uint32_t* out_region_size);
const void* refii_bridge_rex_lookup_heap(const void* memory, uint32_t address);
int32_t refii_bridge_rex_query_region_info(void* heap, uint32_t base_address, void* out_info);

void* refii_bridge_rex_mmio_global_handler(void);
int32_t refii_bridge_rex_mmio_check_load(void* handler, uint32_t address, uint32_t* out_value);
int32_t refii_bridge_rex_mmio_check_store(void* handler, uint32_t address, uint32_t value);

void* refii_bridge_rex_runtime_instance(void);

/// Runtime's `game_data_root()` UTF-8 path written into `out` (NUL-terminated when capacity > 0).
/// Returns the required length (excluding NUL), or 0 when unavailable.
size_t refii_bridge_rex_game_data_root(char* out, size_t capacity);

/// Runtime's `update_data_root()` UTF-8 path written into `out` (NUL-terminated when capacity > 0).
/// Returns the required length (excluding NUL), or 0 when unavailable.
size_t refii_bridge_rex_update_data_root(char* out, size_t capacity);

/// Returns 1 if the guest heap covering [address, address + round_up(size, page_size)) exists,
/// has matching page size, and is completely unallocated/free; otherwise 0.
int32_t refii_bridge_rex_is_heap_range_free(uint32_t address, uint32_t size, uint32_t page_size);

/// Releases a reservation at `address` on its owning guest heap, if kernel memory and heap exist.
void refii_bridge_rex_heap_release(uint32_t address);

void* refii_bridge_rex_kernel_state(void);

/// Guest virtual memory base pointer (`kernel_state()->memory()->virtual_membase()`), evaluated on
/// the host side so payload code (compiled with a different C++ STL ABI) never dereferences
/// `rex::memory::Memory` member offsets directly.
uint8_t* refii_bridge_rex_virtual_membase(void);

void* refii_bridge_rex_xthread_current(void);

/// Current guest XThread's guest KTHREAD address (`XThread::GetCurrentThread()->guest_object()`),
/// or 0 outside a guest thread. Evaluated on the host side so payload code never dereferences
/// `rex::system::XObject` member offsets across C++ STL ABIs.
uint32_t refii_bridge_rex_xthread_guest_object(void);
int32_t refii_bridge_rex_xthread_is_in_thread(void);
void refii_bridge_rex_xthread_set_last_error(uint32_t error_code);
void refii_bridge_rex_xthread_enqueue_apc(void* thread, uint32_t normal_routine,
                                          uint32_t normal_context, uint32_t arg1,
                                          uint32_t arg2);

void refii_bridge_rex_vd_query_video_mode(void* video_mode);
uint32_t refii_bridge_rex_nt_set_event(uint32_t handle, void* previous_state);

void* refii_bridge_rex_default_logger(void);
void refii_bridge_rex_logger_flush(void* logger);

void refii_bridge_rex_global_critical_region_lock(void);
int32_t refii_bridge_rex_global_critical_region_try_lock(void);
void refii_bridge_rex_global_critical_region_unlock(void);

// CVAR REGISTRATION. The payload defines cvars of its own -- the Lua runtime's ten, since its
// sources compile into the payload rather than shipping as a library -- and rex::cvar's
// registry lives in the runtime. FlagEntry cannot cross: it holds std::function and
// std::string. So the scalars and text cross as C, and the two accessors cross as function
// pointers the payload owns, keyed BY NAME so one fixed pair serves every cvar instead of a
// trampoline each.
//
// `lifecycle` and `is_debug_only` are passed rather than defaulted because the chain methods
// (.lifecycle(), .debug_only()) mutate them after construction, and re-registering is how the
// payload side replays that. A custom validator cannot cross and is not supported here.
int32_t refii_bridge_rex_cvar_register(
    const char* name, uint32_t type, const char* category, const char* description,
    const char* default_value, uint32_t lifecycle, int32_t is_debug_only,
    int32_t (*setter)(const char* name, const char* value),
    size_t (*getter)(const char* name, char* out, size_t capacity));
void refii_bridge_rex_cvar_unregister(const char* name);
}  // extern "C"
