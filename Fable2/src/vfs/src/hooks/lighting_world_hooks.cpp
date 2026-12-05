#include <cstdint>
#include <cstring>

#include <rex/ppc.h>

#include "core/guest_build.h"
#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_CECGraphicAppearanceLight_SetAsActive);
REX_EXTERN(__imp__rex_CECGraphicAppearanceLight_MarkDirty);
REX_EXTERN(__imp__rex_Weather_AddSnowPush);

namespace {

constexpr uint32_t kLightEntityOffset = 4u;
constexpr uint32_t kEntityRecordHashOffset = 0x1Cu;
constexpr uint32_t kLightBlueOffset = 16u;
constexpr uint32_t kLightGreenOffset = 17u;
constexpr uint32_t kLightRedOffset = 18u;
constexpr uint32_t kLightRangeOffset = 24u;
constexpr uint32_t kLightActiveOffset = 136u;

constexpr uint32_t kWeatherPushSlotsOffset = 80u;
constexpr uint32_t kWeatherPushInvDistOffset = 336u;
constexpr uint32_t kWeatherClockTu1 = 0x83496E18u;

bool PlausibleGuest(uint32_t address) { return address >= 0x10000u && address < 0xC0000000u; }

uint32_t LoadGuestU32(const uint8_t* base, uint32_t address) {
  uint32_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  return __builtin_bswap32(raw);
}

uint8_t LoadGuestU8(const uint8_t* base, uint32_t address) { return base[address]; }

float LoadGuestF32(const uint8_t* base, uint32_t address) {
  const uint32_t bits = LoadGuestU32(base, address);
  float value = 0.0f;
  std::memcpy(&value, &bits, sizeof(value));
  return value;
}

double LoadGuestF64(const uint8_t* base, uint32_t address) {
  uint64_t raw = 0u;
  std::memcpy(&raw, base + address, sizeof(raw));
  const uint64_t swapped = __builtin_bswap64(raw);
  double value = 0.0;
  std::memcpy(&value, &swapped, sizeof(value));
  return value;
}

void EmitF2LightState(const uint8_t* base, uint32_t light, bool include_color_and_radius) {
  const uint32_t entity = LoadGuestU32(base, light + kLightEntityOffset);
  if (!PlausibleGuest(entity)) {
    return;
  }
  const uint32_t record_hash = LoadGuestU32(base, entity + kEntityRecordHashOffset);
  if (record_hash == 0u) {
    return;
  }

  RefiiLightStateChangeEvent ev{};
  ev.record_hash = record_hash;
  ev.entity_addr = entity;
  ev.active = LoadGuestU8(base, light + kLightActiveOffset) != 0u ? 1u : 0u;
  if (include_color_and_radius) {
    constexpr float kInv255 = 1.0f / 255.0f;
    ev.flags = static_cast<uint8_t>(REFII_LIGHT_EVENT_HAS_COLOR | REFII_LIGHT_EVENT_HAS_RADIUS);
    ev.b = static_cast<float>(LoadGuestU8(base, light + kLightBlueOffset)) * kInv255;
    ev.g = static_cast<float>(LoadGuestU8(base, light + kLightGreenOffset)) * kInv255;
    ev.r = static_cast<float>(LoadGuestU8(base, light + kLightRedOffset)) * kInv255;
    ev.radius = LoadGuestF32(base, light + kLightRangeOffset);
  }
  refii_bridge_lighting_push_light_state(&ev);
}

}  // namespace

REX_EXTERN(rex_CECGraphicAppearanceLight_SetAsActive) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t light = ctx.r3.u32;
  __imp__rex_CECGraphicAppearanceLight_SetAsActive(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr && PlausibleGuest(light)) {
    EmitF2LightState(base, light, false);
  }
}

REX_EXTERN(rex_CECGraphicAppearanceLight_MarkDirty) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t light = ctx.r3.u32;
  __imp__rex_CECGraphicAppearanceLight_MarkDirty(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr && PlausibleGuest(light)) {
    EmitF2LightState(base, light, true);
  }
}

REX_EXTERN(rex_Weather_AddSnowPush) {
  refii_bridge_ensure_alternate_signal_stack();
  const uint32_t weather = ctx.r3.u32;
  __imp__rex_Weather_AddSnowPush(ctx, base);
  if (refii_bridge_is_classic_renderer() == 0 && base != nullptr && PlausibleGuest(weather)) {
    RefiiSnowPushEvent ev{};
    ev.clock_seconds =
        static_cast<float>(LoadGuestF64(base, refii::guest::Address(kWeatherClockTu1)));
    for (uint32_t i = 0u; i < 64u; ++i) {
      ev.slots[i] = LoadGuestF32(base, weather + kWeatherPushSlotsOffset + i * 4u);
    }
    for (uint32_t i = 0u; i < 8u; ++i) {
      ev.slots[64u + i] = LoadGuestF32(base, weather + kWeatherPushInvDistOffset + i * 4u);
    }
    refii_bridge_lighting_push_snow_pushes(&ev);
  }
}
