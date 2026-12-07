// refii - Fable 3's render passes that Godot owns, skipped in Modern. Classic runs them: its
// translated shaders and light feed read what they leave behind.
//
// Every address is the Fable 3 TU3 IDB; the disc's are in the config rows.
//
// The frame sub_821989D8 runs them on the view path, after the pre-warm driver, while the view's
// +0x48 is set (`lbz r11,0x48(r30)` 0x82198CD4):
//   0x82198CE4 sub_821E8820(scene)       tag-34 fades: scene+1000 tag 0x22, fade at +436
//   0x82198CEC sub_82272C18(view)        tags 11/10/9/8 collected, each light's vtable +96, the
//                                        shadow sun picked (dword_835973C0)
//   0x82198CF8 sub_82190690(scene, view) the shadow cache sub_82260A60(scene+0x4E8) (0x821906B8),
//                                        the light manager sub_82231588(scene+0x4F4, view)
//                                        (0x821906CC) and the spatial-index drain
//                                        sub_82D05D18(scene+0x4F8) (0x821906DC)
//   0x82198D2C sub_82250408(tag 24)      atmospheric scattering and the sky lookup textures
// Two of them are reached from outside the frame too, and are hooked on the function itself so
// those callers are cut with it: the fades and the shadow cache, from the view pre-warm
// sub_82C8D540 (0x82C8D614, 0x82C8D628) and from sub_82C8D8A0 (0x82C8DD14, 0x82C8DD1C), which the
// command stream sub_822A07D8 runs (0x822A1F2C). No caller reads their r3.
//
// The shadow cache sub_82260A60 is 16 slots from this+0x60, 0x1C0 bytes each (`li r29,0x10`
// 0x82260A74), rebuilding a slot's level chain when its source changed by more than this+0x1C40,
// and bumping this+0x1C44 (0x82260AE8).
//
// The spatial index under scene+0x4F8 has no Fable 2 counterpart. sub_82D04C30 queues an object
// (lights of tag 8/9 with +343 set; tags 2..5 and 34) only when the queue does not already hold
// it (std::find, sub_82D070B0); sub_82D04DA8 erases it from both queues when it leaves the scene.
// With the drain skipped the queues hold at most every such object of the scene once.

#include <cstdint>

#include <rex/ppc.h>

#include "core/payload_bridge.h"

REX_EXTERN(__imp__rex_Scene_UpdateTag34Fades);
REX_EXTERN(__imp__rex_Scene_CollectLightsAndVis);
REX_EXTERN(__imp__rex_Scene_PrepareWorldPasses);
REX_EXTERN(__imp__rex_Scene_ShadowAtlas16);
REX_EXTERN(__imp__rex_Scene_EvalAtmosphere);

REX_EXTERN(rex_Scene_UpdateTag34Fades) {
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_Scene_UpdateTag34Fades(ctx, base);
}

REX_EXTERN(rex_Scene_CollectLightsAndVis) {
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_Scene_CollectLightsAndVis(ctx, base);
}

REX_EXTERN(rex_Scene_PrepareWorldPasses) {
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_Scene_PrepareWorldPasses(ctx, base);
}

REX_EXTERN(rex_Scene_ShadowAtlas16) {
  if (refii_bridge_is_classic_renderer() == 0) {
    return;
  }
  __imp__rex_Scene_ShadowAtlas16(ctx, base);
}

REX_EXTERN(rex_Scene_EvalAtmosphere) {
  if (refii_bridge_is_classic_renderer() == 0) {
    ctx.r3.u64 = 0u;
    return;
  }
  __imp__rex_Scene_EvalAtmosphere(ctx, base);
}
