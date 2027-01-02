#include "core/refii_mod.h"

#include <limits>

// A villager forgets the lasting part of a gift or a deed when its effect runs out while the hero is
// away. This is a Fable 2 defect: the load of the villager's opinion drops such an event, and nothing
// has added its lasting part yet.
//
// The load (CECOpinionReaction_vf6, TU1 `sub_82793590` / disc `sub_82765BA0`) reads each event's start
// frame with Serializer_SerializeInt32 and compares "now" with the event's end:
//
//     82767168  bl     Serializer_SerializeInt32     ; the start frame
//     82767398  fcmpu  cr6, f30, f8                  ; now against start + LeadIn + LeadOut
//
// f30 is "now", and the load uses it for nothing else. Once the start frame is read it becomes the
// lowest float, so no event counts as run out and the load puts each one on its list. The game's own
// expiry runs next: it adds the lasting part once, within the game's limits, and removes the event.
//
// A mod hooks whole functions only, so the one call is known by its return address. The TU1 address is
// the disc one plus 0x2D9F0, as for the rest of the class.

REFII_MOD_ORIGINAL(rex_Serializer_SerializeInt32);

namespace {

constexpr uint32_t kEventStartReadTu1 = 0x82794B5Cu;
constexpr uint32_t kEventStartReadDisc = 0x8276716Cu;
constexpr float kBeforeEveryEvent = std::numeric_limits<float>::lowest();

}  // namespace

REX_EXTERN(rex_Serializer_SerializeInt32) {
  const uint32_t caller = static_cast<uint32_t>(ctx.lr);
  __imp__rex_Serializer_SerializeInt32(ctx, base);

  if (caller == refii::guest::Pick(kEventStartReadTu1, kEventStartReadDisc)) {
    ctx.f30.f64 = kBeforeEveryEvent;
  }
}
