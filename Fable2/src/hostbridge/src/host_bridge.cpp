// refii - Fable 2 host bridge core lifecycle, build helpers, no-GPU driver, and shared internal helpers.

#include "fable2_bridge_internal.h"

#if defined(REXGLUE_ENABLE_REXNET)
#include <rex/net/rexnet.h>
#include <rex/net/rexnet_ffi.h>
#include <rex/net/pseudonym.h>
#endif

using namespace refii::hostcore;
using namespace refii::fable2::bridge;

namespace refii::fable2::bridge {

std::string ReadGuestString(const uint8_t* base, uint32_t handle, std::size_t cap) {
    // Reject non-virtual ranges and unaligned handle/inner slots (e.g. freed ASCII text like "ALL]")
    // before issuing a guarded guest read. Character buffers themselves may be byte-aligned.
    const auto plausible_ptr = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u && (a & 3u) == 0u; };
    const auto plausible_chars = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (base == nullptr || !plausible_ptr(handle)) {
        return std::string();
    }
    const uint32_t inner = GuestWordAt(base, handle);
    if (inner == 0 || !plausible_ptr(inner)) {
        return std::string();
    }
    const uint32_t characters = GuestWordAt(base, inner);
    if (!plausible_chars(characters)) {
        return std::string();
    }
    // A 64-byte block at a time, never across one: a read reaches no page the characters up to the
    // NUL do not already lie on. This runs for every attachment's dummy on every guest frame.
    std::string out;
    while (out.size() < cap) {
        const uint32_t at = characters + static_cast<uint32_t>(out.size());
        const std::size_t chunk = std::min<std::size_t>(64u - (at & 63u), cap - out.size());
        char block[64];
        CopyGuest(base, at, block, chunk);
        const void* end = std::memchr(block, 0, chunk);
        if (end != nullptr) {
            out.append(block, static_cast<const char*>(end) - block);
            break;
        }
        out.append(block, chunk);
    }
    return out;
}

/// A guest WIDE string handle. The game has TWO string classes and they are not
/// interchangeable:
///
///   * `char***` — two hops to 8-bit characters. Element names, region names, the record names
///     at `record+8`. `ReadGuestString` above reads this one, and it is correct for it.
///   * The refcounted LHString — the SAME two hops, but the characters are UTF-16 and the block
///     carries its own length. Verified by decompile, not taken from a report: `sub_822D6408`
///     allocates a 16-byte block and counts its source as `_WORD`; `sub_82B3FDC8` finishes with
///     `a1[1] = count`, `*(_WORD *)(2*count + data) = 0` and `XMemCpy(data, src, 2 * count)`.
///     Its formatter `sub_8230AE78` prints through the wide literal at 0x820A3D7C, whose bytes
///     are `00 25 00 64 00 00` — `L"%d"`.
///
/// Block layout, from `sub_82B3FDC8`: `+0` character data, `+4` length in WIDE UNITS, `+8`
/// capacity in bytes with a flag in bit 0, `+12` refcount (the word `sub_822B88A8` reserves on
/// when it assigns a handle).
///
/// Reading this class byte-wise returns EMPTY for all ASCII content, because the high byte of
/// every unit is the 0 the walk stops at — the guest is big-endian. That is what left the good
/// and evil deed sprites with an icon and no amount.
///
/// UTF-16 BE out as UTF-8, basic plane only: a surrogate pair cannot appear in these strings,
/// and emitting a lone surrogate is worse than stopping at it.
std::string ReadGuestWideString(const uint8_t* base, uint32_t handle, uint32_t cap) {
    const auto plausible_ptr = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u && (a & 3u) == 0u; };
    const auto plausible_chars = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    if (base == nullptr || !plausible_ptr(handle)) {
        return std::string();
    }
    const uint32_t block = GuestWordAt(base, handle);
    if (!plausible_ptr(block)) {
        return std::string();  // the guest's own empty string
    }
    const uint32_t characters = GuestWordAt(base, block);
    if (!plausible_chars(characters)) {
        return std::string();
    }

    uint32_t length = GuestWordAt(base, block + 4u);
    if (length > cap) {
        length = cap;
    }

    std::string out;
    for (uint32_t c = 0; c < length; ++c) {
        const uint16_t unit = GuestHalfAt(base, characters + (c * 2u));
        if (unit == 0) {
            break;
        }

        if (unit < 0x80u) {
            out.push_back(static_cast<char>(unit));
        } else if (unit < 0x800u) {
            out.push_back(static_cast<char>(0xC0u | (unit >> 6)));
            out.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
        } else {
            out.push_back(static_cast<char>(0xE0u | (unit >> 12)));
            out.push_back(static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | (unit & 0x3Fu)));
        }
    }

    return out;
}

/// FNV-1 over a name, the hash Babel keys on — multiply then xor, 32-bit.
uint32_t RefiiFnv1(const std::string& text) {
    uint32_t hash = 0x811C9DC5u;
    for (const char c : text) {
        hash = (hash * 0x01000193u) ^ static_cast<uint8_t>(c);
    }

    return hash;
}

/// The player's hero ENTITY, or 0 when there is not one yet. One walk, shared by every proxy
/// below; from `sub_826B83D0` / `sub_82264230`:
///
///   game = *(*(0x83496AB8) + 12); sess = *(game + 0x8C)
///   key  = (bytes sess+0x34 && sess+0x35) ? 1 : 2          -- the co-op slot choice
///   hero = PlayerEntityForKey(key)                          -- EM slot first, player map second
///
/// ONE RESOLVER: the key is chosen here, the entity for it comes from `PlayerEntityForKey`, so
/// the hero, player one and player two can never be different addresses for the same key.
/// Every failure is 0, meaning "no hero", not "error": before a save is loaded there is none.
uint32_t ResolvePlayerHero(const uint8_t* base) {
    // Change-keyed: the step that refused, so a blank readout names its cause once.
    static std::atomic<int> last_step{-1};
    const auto refuse = [&](int step, uint32_t detail) {
        if (last_step.exchange(step) != step) {
            REXLOG_INFO("Refii hero resolver: no hero — refused at step {} (detail {:08X})", step, detail);
        }
        return 0u;
    };

    if (base == nullptr) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t game_root = read32(refii::guest::Address(0x83496AB8u));
    if (!plausible(game_root)) return refuse(1, game_root);
    const uint32_t game = read32(game_root + 12u);
    if (!plausible(game)) return refuse(2, game);

    // THE MANAGER ITSELF, not the game object's counted copy at +0x8C: `g_XrnmNetContext`
    // (0x83497490). A title-joined client had the copy empty in game, so this read 0 there and
    // the joiner's whole hero pipeline — vitals, inventory, the weapons fold — went blank.
    uint32_t session = read32(refii::guest::Address(0x83497490u));
    if (!plausible(session)) session = read32(game + 0x8Cu);
    if (!plausible(session)) return refuse(3, session);
    // Local co-op with player two's pause open: the menus are player two's (the payload's
    // MenusActForPlayerTwo, the same owner sample).
    const bool menus_for_two = refii_bridge_menu_owner_two() != 0 && read32(game + 0x11Cu) == 2u;
    const uint32_t player_key =
        menus_for_two || !(read8(session + 0x34u) != 0u && read8(session + 0x35u) != 0u) ? 2u : 1u;

    // In a session at all: +0x34 is the "in a session" byte, +0x36 the joiner bit. Solo reads
    // as host (+0x34 and +0x35 set, +0x36 clear), so this is false for a single-player run.
    const bool in_session = read8(session + 0x34u) != 0u && read8(session + 0x36u) != 0u;

    // PREFER THE ROLE'S SLOT, FALL BACK TO THE OTHER OUTSIDE A SESSION. Key 2 is right for a
    // joiner IN a session, but the same instance before it joins has only its own solo hero,
    // and a fixed key 2 read nothing there — so the joiner's own hero was never captured for
    // the kit. Solo there is one hero, so the other slot is this player's; in a session it
    // would be the other player's hero, so the lookup refuses.
    uint32_t hero = PlayerEntityForKey(base, player_key);
    if (hero == 0u && !in_session) {
        hero = PlayerEntityForKey(base, player_key == 1u ? 2u : 1u);
    }
    if (hero == 0u) return refuse(4, player_key);
    if (last_step.exchange(0) != 0) {
        REXLOG_INFO("Refii hero resolver: player key {} → entity {:08X}", player_key, hero);
    }
    return hero;
}

/// The player map's record for key 1 or 2 — the sorted stride-12 map `{s32 key, u32 record,
/// u32}` at `game+0x9C` (+8 begin, +12 end), as `sub_82264230`'s lower_bound reads it — or 0.
/// The record is the Player object: `+16` its entity handle's control block, `+0x28` its pad.
uint32_t PlayerMapRecordForKey(const uint8_t* base, uint32_t wanted) {
    if (base == nullptr) return 0u;
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const uint32_t game_root = read32(refii::guest::Address(0x83496AB8u));
    if (!plausible(game_root)) return 0u;
    const uint32_t game = read32(game_root + 12u);
    if (!plausible(game)) return 0u;
    const uint32_t player_map = read32(game + 0x9Cu);
    if (!plausible(player_map)) return 0u;
    uint32_t entry = read32(player_map + 8u);
    const uint32_t entries_end = read32(player_map + 12u);
    if (!plausible(entry) || entries_end < entry || (entries_end - entry) > 12u * 64u) return 0u;
    for (; entry < entries_end; entry += 12u) {
        if (read32(entry) != wanted) continue;
        const uint32_t record = read32(entry + 4u);
        return plausible(record) ? record : 0u;
    }
    return 0u;
}

/// The entity of player 1 or 2, or 0.
///
/// THE GUEST'S OWN ACCESSORS FIRST. The entity manager keeps the two player entities in its own
/// slots — `EM+104` (object at `+108`) is player one, `EM+112` (object at `+116`) is player two:
/// `sub_8222C1B8` / `sub_828E5A78`, filled by `sub_82363BA0` when the entity with UniqueID 1 or
/// 2 registers. The player map at `game+0x9C` is tried second: a CLIENT's map has no key 1 (the
/// host's hero is a replica there) and a HOST's map was seen holding only key 1 with player two
/// up (2026-10-07, live), so a walk that trusted it alone reported the partner as 0 — Godot
/// then drew, posed and ranged that body like a villager, and the held-weapon export found no
/// body to read.
uint32_t PlayerEntityForKey(const uint8_t* base, uint32_t wanted) {
    if (base == nullptr) return 0u;
    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };
    const uint32_t game_root = read32(refii::guest::Address(0x83496AB8u));
    if (!plausible(game_root)) return 0u;
    const uint32_t game = read32(game_root + 12u);
    if (!plausible(game)) return 0u;

    if (wanted == 1u || wanted == 2u) {
        // `**(game+88)+4`: the entity manager, as `sub_8246C970` reads it at 0x8246C9A8.
        const uint32_t holder = read32(game + 88u);
        const uint32_t slot = plausible(holder) ? read32(holder + 4u) : 0u;
        const uint32_t manager = plausible(slot) ? read32(slot) : 0u;
        const uint32_t object = !plausible(manager) ? 0u
                                : wanted == 1u ? refii_bridge_hero_one_holder(base, manager)
                                               : read32(manager + 116u);
        const uint32_t entity = plausible(object) ? read32(object) : 0u;
        if (plausible(entity)) return entity;
    }

    const uint32_t record = PlayerMapRecordForKey(base, wanted);
    if (record == 0u) return 0u;
    const uint32_t control = read32(record + 16u);
    if (!plausible(control)) return 0u;
    const uint32_t hero = read32(control);
    return plausible(hero) ? hero : 0u;
}

/// One component off an entity by id, or 0 when the entity does not carry it.
///
/// Check the presence bitmask FIRST — eight dwords at `entity+0x24`. The engine's own slow
/// path returns garbage on a miss rather than null, so skipping it succeeds with rubbish.
///
/// Then the accelerator: a byte table at `entity+0x8C` indexed by component id, giving the slot
/// in the sorted stride-8 `{s32 id, u32 ptr}` vector at `entity+0x48`..`+0x4C`. When there is no
/// accelerator the vector is walked. The id is re-checked after the accelerator hop, which the
/// guest does not do: another thread may be rebuilding the table and a stale slot index would
/// hand back a different component.
uint32_t EntityComponent(const uint8_t* base, uint32_t entity, uint32_t id) {
    if (base == nullptr || id >= 256u) {
        return 0u;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };
    const auto read8 = [base](uint32_t at) { return GuestByteAt(base, at); };
    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    if (!plausible(entity)) {
        return 0u;
    }

    const uint32_t present = read32(entity + 0x24u + (id / 32u) * 4u);
    if (((present >> (id % 32u)) & 1u) == 0u) {
        return 0u;
    }

    const uint32_t pairs = read32(entity + 0x48u);
    const uint32_t pairs_end = read32(entity + 0x4Cu);
    if (!plausible(pairs) || pairs_end < pairs || (pairs_end - pairs) > 8u * 512u) {
        return 0u;
    }

    const uint32_t accelerator = read32(entity + 0x8Cu);
    if (plausible(accelerator)) {
        const uint32_t slot = read8(accelerator + id);
        const uint32_t at = pairs + 8u * slot;
        if (at + 8u <= pairs_end && read32(at) == id) {
            const uint32_t component = read32(at + 4u);
            return plausible(component) ? component : 0u;
        }
    }

    for (uint32_t at = pairs; at + 8u <= pairs_end; at += 8u) {
        if (read32(at) == id) {
            const uint32_t component = read32(at + 4u);
            return plausible(component) ? component : 0u;
        }
    }

    return 0u;
}

/// Encodes the guest LHString whose HANDLE sits at `at` as NUL-terminated UTF-8 into `out`.
///
/// Returns the bytes written INCLUDING the terminator, so a caller packing several strings back
/// to back advances by the return value. Writes just the terminator for an absent or unreadable
/// string, which keeps one entry per name even when a name has no text yet — a caller joining
/// parallel arrays must not have them slip.
///
/// The Rep layout is the guest's usual one, verified in `sub_82425DD0`'s neighbours and used
/// identically by the element-text walker: `+0` UTF-16 data, `+4` length in code units, and the
/// characters are BIG-endian like everything else the guest wrote. Only the basic plane is
/// handled — a surrogate pair would be a string outside it, and emitting a lone surrogate is
/// worse than stopping at it.
uint32_t write_guest_wide_string(const uint8_t* base, uint32_t at, char* out,
                                        uint32_t capacity) {
    if (out == nullptr || capacity == 0u) {
        return 0u;
    }

    // `at == 0` is the caller's way of saying "no string here" — the save-card reader uses it
    // for a card whose description has not been built yet. Guarded rather than left to the
    // plausibility test below, because address 0 is a real, readable place in the guest's
    // address space and reading it would be a genuine read of the wrong thing.
    if (at == 0u) {
        out[0] = '\0';
        return 1u;
    }

    const auto read32 = [base](uint32_t address) -> uint32_t { return GuestWordAt(base, address); };
    const auto plausible = [](uint32_t address) {
        return address >= 0x10000u && address < 0xC0000000u;
    };

    uint32_t written = 0;
    const uint32_t rep = read32(at);
    if (plausible(rep)) {
        const uint32_t chars = read32(rep);
        const uint32_t length = read32(rep + 4u);
        if (plausible(chars) && length > 0u && length < 512u) {
            for (uint32_t c = 0; c < length; ++c) {
                const uint16_t unit = GuestHalfAt(base, chars + (c * 2u));
                if (unit == 0) {
                    break;
                }

                char encoded[3];
                uint32_t bytes = 0;
                if (unit < 0x80u) {
                    encoded[0] = static_cast<char>(unit);
                    bytes = 1;
                } else if (unit < 0x800u) {
                    encoded[0] = static_cast<char>(0xC0u | (unit >> 6));
                    encoded[1] = static_cast<char>(0x80u | (unit & 0x3Fu));
                    bytes = 2;
                } else {
                    encoded[0] = static_cast<char>(0xE0u | (unit >> 12));
                    encoded[1] = static_cast<char>(0x80u | ((unit >> 6) & 0x3Fu));
                    encoded[2] = static_cast<char>(0x80u | (unit & 0x3Fu));
                    bytes = 3;
                }

                if (written + bytes + 1u >= capacity) {
                    break;
                }

                for (uint32_t b = 0; b < bytes; ++b) {
                    out[written++] = encoded[b];
                }
            }
        }
    }

    out[written++] = '\0';
    return written;
}

}  // namespace refii::fable2::bridge

namespace {

/// Guest globals and device fields the no-GPU latch needs. All IDA-proven against
/// `default.xex`; see ArmGuestNoGpuMode for the proof chain.
constexpr refii::guest::Addr kGuestDevicePointer{0x83360364u};  // g_D3DDevice_PresentModule

constexpr uint32_t kDeviceNoGpuFlagByte = 0x2ABDu;     // dev+0x2ABD

constexpr uint8_t kDeviceNoGpuFlagBit = 0x02u;         // "GPU is dead" latch

constexpr uint32_t kDeviceDebugConsumer = 0x541Cu;     // dev+0x541C, NULL in retail

constexpr uint32_t kDeviceOutstandingIbs = 0x2B00u;    // dev+0x2B00

// Atomics: armed in-line by rex_D3DDevice_InitializeRingBuffer (and checked on step).
std::atomic<bool> g_no_gpu_armed{false};

std::atomic<uint32_t> g_guest_device{0};

/// Puts Fable 2's own D3D into the "no GPU present" mode it ships with.
///
/// THE PROBLEM. With no GPU behind it, the guest boots, initialises its ring buffer,
/// and then parks forever in `D3D_CDevice_BlockOnFence` (0x82242668) spinning on the
/// fence write-back at `*(*(dev+0x2A90))` that only a command processor would ever
/// advance. The spin does not yield — it pegs a core — and it is reached from
/// `D3DDevice_BlockUntilIdle` on the SECOND `D3D_InitializeRingBuffer` entry. That is
/// where every run has been stopping, ~34ms into boot, long before any game logic.
///
/// THE FIX IS THE GAME'S OWN. Bit 0x02 of `dev+0x2ABD` is a one-way latch that D3D
/// checks in three places:
///   * `D3D_CDevice_AddCallsToPrimaryBuffer` (0x822866F8) returns without emitting PM4,
///     without advancing the write index, and WITHOUT the doorbell store at 0x82286870
///     — the only `0x7FC80714` MMIO write in the image. D3D9 stops posting.
///   * `D3D_CDevice_SetFence` (0x822986EC) writes the fence and ring position into the
///     write-back block ITSELF, from the CPU, exactly as the GPU would have.
///   * `D3D_CBlocker_Check` (0x82BA1FF8) returns 0, so every GPU wait in the binary
///     exits on its first iteration — including the spin above.
/// Nothing in the executable ever clears the bit; a census of all 17 stores to
/// `dev+0x2ABD` found only `ori 2` and `ori 3` setters, and `StopWorkerQueue`'s
/// `andi 0xDF` preserves it.
///
/// WHY THE GUEST CANNOT DO IT ALONE. It tries. `D3D_CDevice_KickOff` sets this very bit
/// at 0x821E8FA0 when `VdIsHSIOTrainingSucceeded` reported failure — which our stub
/// does. But the store sits AFTER a `BlockOnFence` at 0x821E8F94, so the guest has to
/// survive the wait in order to reach the flag that would have skipped it. The hang
/// handler would also latch it, but only after `D3D_CBlocker_Check`'s 5000-tick
/// deadline, and that deadline is measured against a KTHREAD field the host never
/// advances, so it never expires. Hence: the host sets it.
///
/// SAFE TO ARM LATE. `D3D_CBlocker_Check` is re-evaluated every iteration of every
/// spin, so arming after the guest is already parked releases it just the same. That is
/// why polling from the step loop is sufficient and no hook is needed.
///
/// Requires `dev+0x541C == 0` (a debug/PIX command consumer, with no store anywhere in
/// the executable — NULL in retail). A non-NULL consumer would take precedence in both
/// `AddCallsToPrimaryBuffer` and `SetFence`, so the arm is skipped if one is present.
void ArmGuestNoGpuMode() {
    if (g_no_gpu_armed) {
        return;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return;
    }

    // Guest memory is big-endian; these are plain aligned loads the guest also does.
    const auto load_be32 = [base](uint32_t guest_address) { return GuestWordAt(base, guest_address); };

    const uint32_t device = load_be32(kGuestDevicePointer);
    if (device == 0) {
        // Device not created yet; try again next step.
        return;
    }

    if (load_be32(device + kDeviceDebugConsumer) != 0) {
        REXLOG_WARN(
            "Refii host: dev+0x541C is non-NULL; leaving the no-GPU latch alone");
        g_no_gpu_armed = true;
        return;
    }

    const uint8_t before = GuestByteAt(base, device + kDeviceNoGpuFlagByte);
    const uint8_t latched = static_cast<uint8_t>(before | kDeviceNoGpuFlagBit);
    StoreGuest(base, device + kDeviceNoGpuFlagByte, &latched, sizeof(latched));
    g_no_gpu_armed = true;
    g_guest_device = device;

    REXLOG_INFO(
        "Refii host: armed the guest's no-GPU mode (device=0x{:08X}, "
        "dev+0x2ABD 0x{:02X} -> 0x{:02X})",
        device, before, latched);
}

/// Keeps `D3DDevice_BlockUntilIdle` satisfiable.
///
/// This is the ONE GPU wait the no-GPU latch does not cover. `D3DDevice_BlockUntilIdle`
/// (loop at 0x82BA27A4) spins on `dev+0x2B00 == 0` with no CBlocker, no watchdog and no
/// escape hatch of any kind — the only unguarded spin of its class in the binary:
///
///     82ba27a4  lwz   r11, 0x2B00(r31)
///     82ba27a8  cmpwi cr6, r11, 0
///     82ba27ac  bne   cr6, loc_82BA27A4
///
/// `D3D_CDevice_QueueIndirectBuffer` INCREMENTS it, and nothing in the guest ever
/// decrements it — on hardware the GPU retired those indirect buffers. The increment is
/// by zero at four of its five call sites, but `D3D_StopWorkerQueue` passes one, and
/// that is reached from `D3DDevice_EndTiling` — a path Fable 2 does use. So the counter
/// can become nonzero and then never come back down, wedging the guest permanently with
/// no diagnostic.
///
/// Zeroing it every step is correct precisely BECAUSE there is no GPU: with nothing to
/// retire indirect buffers, "outstanding" can only ever grow. The binary's own hang
/// handler does exactly this write at 0x82BA7678.
/// Retires the guest's command-stream rings, which nothing else does headless.
///
/// The guest reserves ring space through `sub_8222ABE0`, and when the ring looks full it
/// SPINS — `Sleep(0)` with no timeout and no GPU-dead check:
///
///     while ( a1[9] >= a1[8] ) {                       /*0x8222ACB4*/
///       if ( v6 + a1[8] <= a1[9] ) break;
///       sub_82CC2E80(0);                                // Sleep(0)
///       sub_821A5BD0(a1); }                             // re-read the reader window
///
/// and `sub_821A5BD0` sources that window from exactly one place:
///
///     v2 = a1[16];  a1[9] = v2;                         /*0x821A5BF4 / 0x821A5C04*/
///
/// `a1[16]` is +64, the CONSUMER's read-back. Neither function consults `dev+0x2ABD`, so
/// the no-GPU latch above does not release this one — it is a producer waiting on a
/// consumer, not on hardware. With Godot rendering and the guest's commands going nowhere,
/// there is no consumer, so the reserve waits forever. Measured: a New Game parks here
/// before `GameFlow_QueueCommand(CmdLevelChange)` at 0x823115D0, which is why the level
/// change is never even queued.
///
/// The retire itself is not invented here. It mirrors the guest's own
/// SceneStreamSyncPublishCursor + SceneStreamRefresh pair, the same mapping the renderer
/// module already implements in RepairFableSceneStreamPublishHandoff — that code is correct
/// but lives behind REFII_BUILD_RENDERER_HOOKS, which is OFF by design because Godot
/// renders. Draining is a command-stream contract, not renderer work, so it belongs here
/// where it is always built.
///
/// Discarding the commands is the right semantic rather than a shortcut: the guest is a
/// simulation server, it states what it would have drawn, and a null device consumes and
/// drops it.
///
/// Four slots, `dword_8349F9B0[0..3]`. Field map (shared with the renderer's):
///   +8 capacity · +12 read cursor · +16 visible end · +20 read limit · +24 last read
///   +28 read cap · +32 write cursor · +36 write consumed · +40 write mark · +52 write wrap
///   +60 published end · +64 READER CONSUMED · +68 published cap
void RetireGuestSceneStreams() {
    // OFF unless asked for: measured harmful (it stops the startup logos playing) and its
    // premise was refuted — the ring is never full when the reserve is blocked. Kept only
    // because the field map below is correct and a real consumer will want it.
    static const bool enabled = [] {
        const char* value = std::getenv("REFII_RETIRE_SCENE_STREAMS");
        return value != nullptr && std::string_view(value) == "1";
    }();
    if (!enabled) {
        return;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return;
    }

    const auto read32 = [base](uint32_t at) { return GuestWordAt(base, at); };

    const auto write32 = [base](uint32_t at, uint32_t value) {
        const uint32_t raw = __builtin_bswap32(value);
        StoreGuest(base, at, &raw, sizeof(raw));
    };

    // A cursor must land inside its own ring. Anything else means we are looking at a slot
    // that is not a scene stream — half-built, freed, or simply another kind of object —
    // and writing to it would be scribbling on guest memory.
    constexpr uint32_t kMaxRingBytes = 16u * 1024u * 1024u;
    const auto sane_offset = [](uint32_t offset, uint32_t cap) {
        return cap != 0u && cap <= kMaxRingBytes && offset <= cap;
    };

    const uint32_t kSchedulerStreams = refii::guest::Address(0x8349F9B0u);

    for (uint32_t slot = 0; slot < 4u; ++slot) {
        const uint32_t object = read32(kSchedulerStreams + slot * 4u);
        if (object < 0x10000u || object >= 0xC0000000u) {
            continue;
        }

        const uint32_t capacity = read32(object + 8u);
        const uint32_t write_cursor = read32(object + 32u);
        const uint32_t write_consumed = read32(object + 36u);
        const uint32_t write_mark = read32(object + 40u);
        const uint32_t write_wrap = read32(object + 52u);
        const uint32_t published_end = read32(object + 60u);
        const uint32_t reader_consumed = read32(object + 64u);
        const uint32_t published_cap = read32(object + 68u);

        if (!sane_offset(write_cursor, capacity) ||
            !sane_offset(write_mark, capacity) ||
            !sane_offset(write_wrap, capacity) ||
            !sane_offset(reader_consumed, capacity)) {
            continue;
        }

        // Publish the writer's boundary and import the reader's, exactly as the guest's own
        // publish does. This does not consume unread messages by itself.
        uint32_t next_published_end = write_mark;
        uint32_t next_published_cap = write_wrap;
        if (reader_consumed < write_cursor || reader_consumed > write_wrap) {
            next_published_cap = capacity;
        }
        if (next_published_end == next_published_cap) {
            next_published_end = 0u;
        }

        // The refresh half. The renderer's version stops at `last_read - 1`, because when
        // the renderer is built there is a real consumer moving the read head and this only
        // has to IMPORT its position. Headless there is no such consumer, so importing a
        // head that never moves publishes a ring that never drains: measured, this left
        // reader_consumed pinned at 0xEF while the writer advanced, which stalls the moment
        // the writer wraps onto it.
        //
        // So the host asserts what a null device actually did: it consumed everything. The
        // read head follows the write head, and reader_consumed sits ONE BEHIND it — the
        // ring's own "empty" encoding, the same `x == 0 ? capacity - 1 : x - 1` the guest
        // uses. That satisfies both of `sub_8222ABE0`'s spins at once, which is the tell
        // that it is the right state rather than a number that happens to unblock one:
        // the pre-wrap loop wants `write >= read` and the post-wrap loop wants the reader
        // not to be trapping the writer, and "empty" is the only state that is both.
        const uint32_t next_reader_consumed =
            write_cursor == 0u ? capacity - 1u : write_cursor - 1u;

        if (!sane_offset(next_reader_consumed, capacity)) {
            continue;
        }

        bool changed = false;
        const auto store_if = [&](uint32_t at, uint32_t was, uint32_t now) {
            if (was != now) {
                write32(at, now);
                changed = true;
            }
        };

        // PRODUCER-FACING FIELDS ONLY.
        //
        // An earlier version also wrote the consumer's own read state — +12 read cursor,
        // +16 visible end, +20 read limit, +24 last read, +28 read cap — mirroring what the
        // renderer's repair does. That killed the process within seconds of guest init, and
        // an A/B with REFII_RETIRE_SCENE_STREAMS=0 confirmed the write was the cause.
        //
        // The reason is that the guest's consumer thread is NOT absent, only starved: it is
        // the one spinning at 0x822DFF2C inside sub_822DFE08, which our own drain logger has
        // been reporting for months. Moving its read head from Godot's thread while it is
        // mid-read hands it a position it never asked for. Publishing the writer's boundary
        // and the space the producer may use is safe; steering the reader is not.
        store_if(object + 36u, write_consumed, reader_consumed);
        store_if(object + 60u, published_end, next_published_end);
        store_if(object + 68u, published_cap, next_published_cap);
        store_if(object + 64u, reader_consumed, next_reader_consumed);

        // Once per slot, so a run says the drain engaged without printing every step.
        static bool announced[4] = {false, false, false, false};
        if (changed && !announced[slot]) {
            announced[slot] = true;
            REXLOG_INFO(
                "Refii host: retiring guest scene stream slot {} (object=0x{:08X} "
                "capacity=0x{:X} write=0x{:X} reader_consumed 0x{:X} -> 0x{:X})",
                slot, object, capacity, write_cursor, reader_consumed,
                next_reader_consumed);
        }
    }
}

void KeepGuestIdleCounterClear() {
    if (!g_no_gpu_armed || g_guest_device == 0) {
        return;
    }

    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return;
    }

    const uint32_t zero = 0;
    StoreGuest(base, g_guest_device + kDeviceOutstandingIbs, &zero, sizeof(zero));
}

namespace remaster {

REXCVAR_DEFINE_BOOL(fx_weapon_augment_always_active, true, "Gameplay",
                    "Keep weapon augmentation particle effects active and playing continuously while moving (walking/running).")
    .lifecycle(rex::cvar::Lifecycle::kHotReload);

PPCFunc* g_original_CAugmentation_MovementCheck = nullptr;

void Hook_CAugmentation_MovementCheck(PPCContext& ctx, uint8_t* base) {
    if (!REXCVAR_GET(fx_weapon_augment_always_active)) {
        if (g_original_CAugmentation_MovementCheck != nullptr) {
            g_original_CAugmentation_MovementCheck(ctx, base);
        }
        return;
    }

    const uint32_t comp = ctx.r3.u32;
    if (comp < 0x10000u || comp >= 0xC0000000u) {
        ctx.r3.u32 = 0;
        return;
    }

    const uint32_t weapon = GuestWordAt(base, comp + 4u);
    if (weapon < 0x10000u || weapon >= 0xC0000000u) {
        ctx.r3.u32 = 0;
        return;
    }

    // Check weapon entity flag: bit 13 at +52 (sub_825A0098: (*(_DWORD *)(weapon + 52) >> 13) & 1)
    const uint32_t flags = GuestWordAt(base, weapon + 52u);
    if (((flags >> 13) & 1u) != 0u) {
        ctx.r3.u32 = 0;
        return;
    }

    // Weapon is equipped and active: keep the effect alive continuously during movement
    ctx.r3.u32 = 1u;
}

void InstallWeaponAugmentationHook() {
    rex::Runtime* runtime = rex::Runtime::instance();
    if (runtime == nullptr || runtime->function_dispatcher() == nullptr) {
        return;
    }

    const uint32_t addr = refii::guest::Address(0x825A0098u);
    PPCFunc* original = runtime->function_dispatcher()->GetFunction(addr);
    if (original != nullptr && g_original_CAugmentation_MovementCheck == nullptr) {
        g_original_CAugmentation_MovementCheck = original;
        runtime->function_dispatcher()->SetFunction(addr, Hook_CAugmentation_MovementCheck);
    }
}

}  // namespace remaster

void Fable2Initialized() {
    remaster::InstallWeaponAugmentationHook();
}

void Fable2BeforeStep() {
    // RE-ASSERT THE RENDER-FENCE HOLD. The world's own Update stamps `engine+176` with the
    // real hand-off time whenever it drains the pending `.engine_level`, so a hold written
    // once at the start of a build is wiped the first time that runs and the guest walks
    // straight into a world Godot has not finished. Costs one pointer walk per step, and
    // only while a build is actually outstanding.
    if (refii_bridge_world_build_pending() != 0) {
        if (auto* memory = SafeKernelMemory()) {
            if (uint8_t* base = memory->virtual_membase()) {
                apply_world_build_hold(base);
            }
        }
    }
}

void Fable2AfterStep() {
    // Cheap until it succeeds, then a single predictable branch.
    ArmGuestNoGpuMode();
    KeepGuestIdleCounterClear();
    // Runs on Godot's thread, which is the point: the guest thread that needs this is
    // the one spinning, so it cannot pump its own ring.
    RetireGuestSceneStreams();

    if (auto* step_memory = SafeKernelMemory()) {
        if (uint8_t* step_base = step_memory->virtual_membase()) {
            refii::vfs::FinishStuckInGameLoadingScreenFromHost(step_base);
        }
    }
}

void Fable2Shutdown() {
}

uint32_t Fable2PollDrunkPlayers() {
    auto* memory = SafeKernelMemory();
    const uint8_t* base = memory != nullptr ? memory->virtual_membase() : nullptr;
    if (base == nullptr) {
        return 0u;
    }
    uint32_t bits = 0u;
    for (uint32_t player = 1u; player <= 2u; ++player) {
        const uint32_t hero = PlayerEntityForKey(base, player);
        const uint32_t drink = hero >= 0x10000u && hero < 0xC0000000u ? EntityComponent(base, hero, 157u) : 0u;
        if (drink < 0x10000u || drink >= 0xC0000000u) {
            continue;
        }
        const uint32_t level = GuestWordAt(base, drink + 12u);
        const uint32_t limit = GuestWordAt(base, drink + 36u);
        float a = 0.0f, b = 0.0f;
        std::memcpy(&a, &level, sizeof(a));
        std::memcpy(&b, &limit, sizeof(b));
        if (a >= b) {
            bits |= 1u << (player - 1u);
        }
    }
    return bits;
}

void Fable2OnWorldBuildPending(bool /*pending*/) {
    if (auto* memory = SafeKernelMemory()) {
        if (uint8_t* base = memory->virtual_membase()) {
            apply_world_build_hold(base);
        }
    }
}

/// The device's constant shadows: `sub_8221A880` writes VS cN at dev + 16*(N+120) and
/// `sub_82214E30` PS cN at dev + 16*(N+376), dev = *(0x83360364).
bool Fable2ConstantShadows(const uint8_t* base, uint32_t* out_vs, uint32_t* out_ps) {
    const uint32_t device = GuestWordAt(base, refii::guest::Address(0x83360364u));
    if (device < 0x10000u || device >= 0xC0000000u) {
        return false;
    }
    *out_vs = device + 0x780u;
    *out_ps = device + 0x1780u;
    return true;
}

const bool g_fable2_registered = [] {
    TitleCallbacks callbacks{};
    callbacks.on_initialized = &Fable2Initialized;
    callbacks.before_step = &Fable2BeforeStep;
    callbacks.after_step = &Fable2AfterStep;
    callbacks.on_shutdown = &Fable2Shutdown;
    callbacks.constant_shadows = &Fable2ConstantShadows;
    callbacks.poll_drunk_players = &Fable2PollDrunkPlayers;
    callbacks.on_world_build_pending = &Fable2OnWorldBuildPending;
    callbacks.read_camera = &Fable2ReadCamera;
    callbacks.read_camera_pair = &Fable2ReadCameraPair;
    callbacks.read_player_camera = &Fable2ReadPlayerCamera;
    callbacks.describe_game_flow_queue = &Fable2DescribeGameFlowQueue;
    callbacks.guest_address = &refii_guest_address;
    callbacks.guest_address_to_named = &refii_guest_address_to_tu1;
    callbacks.guest_build = &refii_guest_build;
    callbacks.use_stated_hud = false;
    callbacks.use_stated_options = false;
    callbacks.read_hud_texts = &Fable2GetHudTexts;
    callbacks.read_hud_meters = &Fable2GetHudMeters;
    callbacks.read_hud_pulser_states = &Fable2GetHudPulserStates;
    callbacks.read_screen_fade = &Fable2GetScreenFade;
    callbacks.read_options_sliders = &Fable2GetOptionsSliders;
    callbacks.read_languages = &Fable2GetLanguages;
    callbacks.find_component = &Fable2FindComponent;
    callbacks.read_skeleton_key = &Fable2SkeletonKey;
    callbacks.entity_uid_offset = 20u;
    callbacks.cloth_distance_offset = 0x2Cu;
    callbacks.comp5_begin_offset = 0x14u;
    callbacks.comp5_end_offset = 0x18u;
    callbacks.comp5_cap_offset = 0x1Cu;
    callbacks.comp5_interior_offset = 0x38u;
    callbacks.comp5_interior_mask = 0x2000u;
    callbacks.comp5_check_bitmask = true;
    callbacks.anim_walk_stats_five_required = false;
    callbacks.classic_scene = &Fable2ClassicScene;
    callbacks.classic_typed_list_offset = 3412u;
    callbacks.classic_node_objects_begin = 12u;
    callbacks.classic_node_objects_end = 16u;
    callbacks.classic_light_manager_offset = 3684u;
    callbacks.classic_intensity_offset = 448u;
    callbacks.classic_range_scale_offset = 452u;
    callbacks.classic_flags_offset = 336u;
    callbacks.classic_light_read_w220 = false;
    callbacks.classic_shadow_params_on_light = false;
    callbacks.classic_halo_hash_on_light = false;
    callbacks.classic_halo_scale_offset = 448u;
    callbacks.classic_halo_span = &Fable2HaloSpan;
    for (uint32_t i = 0u; i < 15u; ++i) {
        callbacks.classic_theme_texture_offsets[i] = 16u * (194u + i);
    }
    callbacks.read_classic_scene_lights = &Fable2GetClassicSceneLights;
    callbacks.read_classic_weather = &Fable2GetClassicWeather;
    callbacks.read_classic_particles = &Fable2GetClassicParticles;
    callbacks.read_classic_trails = &Fable2GetClassicTrails;
    callbacks.use_stated_fx_meshes = true;
    callbacks.fx_twin_table = &Fable2FxTwinTable;
    callbacks.fx_mesh_descriptor_vtable = nullptr;
#if defined(REXGLUE_ENABLE_REXNET)
    callbacks.guest_joined_session = &GuestJoinedSession;
#endif
    RegisterTitle(callbacks);
    return true;
}();

}  // namespace

extern "C" {

/// Whether the guest is IN GAME, as the guest itself states it.
///
/// `byte_83496A5E` — set to 1 by `Game_InitDatabases` at 0x82311648 and cleared by the game
/// mode's shutdown at 0x82311860, with ~150 readers. This is the signal to use rather than
/// inferring from the front end going away: `dword_83496B08` is re-pointed at a 176-byte
/// base-only GUI at that moment, so every front-end field reads out of bounds.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostIsInGame(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    return GuestByteAt(base, refii::guest::Address(0x83496A5Eu));
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSimTick(void) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    uint32_t raw;
    raw = __builtin_bswap32(GuestWordAt(base, refii::guest::Address(0x83319650u)));
    return __builtin_bswap32(raw);
}

/// The guest's own simulation clock, in seconds, and its game-tick counter.
///
/// `sub_82276D10` is the in-game loop; it derives its step from two stated rates
/// (`dbl_83319660` = 15.0 game ticks/s, `dbl_83319668` = 30.0 HF/s, raised from the image's
/// 15.0 at 0x82310900, so the image bytes give the wrong HF rate) and advances its clock by
/// exactly 1/30 s per HF step:
///
///     0x82276f14  fmadd f2, f3, f27, f26     ; base + steps*(1/30)
///     0x82276f18  stfd  f2, 0x110(r31)       ; game+0x110 = the sim clock, seconds
///
/// More than one step behind, it advances one step and re-bases, discarding the lost time:
///
///     82276fa4  cmpwi cr6, r30, 1
///     82276fb0  ble   cr6, loc_82276FC8      ; owed <= 1 -> normal
///     82276fb4  addi  r29, r28, 1            ; advance exactly one
///     82276fb8  fmadd f0, f27, f24, f31      ; f24 = 0.0, so f0 = now
///     82276fbc  stfd  f0, 0x110(r31)         ; sim clock := now
///
/// So the tick rate is not a constant: 15/s while it keeps up, lower under load, with
/// discontinuous resets.
///
/// `out_tick` is `*(*(0x83496AB8) + 0x0C) + 0xFC`, measured from the second deref (the 288-byte
/// loop object), not the 16-byte game root. Zeroed at construction (0x82310630) and incremented
/// once per game tick at 0x821c9044 with no gate — unlike `dword_83319650`, whose increment
/// self-gates on the front GameFlow command matching (0x821d46e8), which is reset to 1 on world
/// teardown (0x8235075c) and saved as "WorldFrame" (0x82350A34).
///
/// Returns 0 when the world is not up, in which case neither output is written.
REFII_HOST_ABI_EXPORT uint32_t RefiiHostGetSimClock(double* out_seconds, uint32_t* out_tick) {
    auto* memory = SafeKernelMemory();
    if (memory == nullptr) {
        return 0;
    }

    uint8_t* base = memory->virtual_membase();
    if (base == nullptr) {
        return 0;
    }

    const auto plausible = [](uint32_t a) { return a >= 0x10000u && a < 0xC0000000u; };

    const uint32_t root = GuestWordAt(base, refii::guest::Address(0x83496AB8u));
    if (!plausible(root)) {
        return 0;
    }

    const uint32_t game = GuestWordAt(base, root + 0xCu);
    if (!plausible(game)) {
        return 0;
    }

    const uint64_t bits = GuestWord64At(base, game + 0x110u);
    double seconds = 0.0;
    std::memcpy(&seconds, &bits, sizeof(seconds));

    // Seconds since the loop based itself. Negative or non-finite is a torn read or a world
    // that has not started.
    if (!std::isfinite(seconds) || seconds < 0.0) {
        return 0;
    }

    if (out_seconds != nullptr) {
        *out_seconds = seconds;
    }

    if (out_tick != nullptr) {
        *out_tick = GuestWordAt(base, game + 0xFCu);
    }

    return 1;
}

REFII_HOST_ABI_EXPORT uint32_t RefiiHostInstallWeaponAugmentHook(void) {
    remaster::InstallWeaponAugmentationHook();
    return remaster::g_original_CAugmentation_MovementCheck != nullptr ? 1u : 0u;
}

}  // extern "C"
