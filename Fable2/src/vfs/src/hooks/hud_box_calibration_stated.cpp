// THE HUD EXPANDABLE BOXES' CALIBRATED RANGE, STATED BY GODOT. A box is a CHUDComponent (vtable
// 0x820014E4 both builds, 48 bytes), made per BoxName element by CHUDExpandableBoxManager vf4 (TU1
// 0x827F0B60 / disc 0x827CD4D0) through its ctor (TU1 sub_823FE500 / disc sub_8257B108):
//   +0x04 element, +0x08 presentation, +0x0C/+0x10 min, +0x14/+0x18 max,
//   +0x1C FNV1(name + "X"), +0x20 FNV1(name + "Y") (`Fnv1HashWithBasis` basis 0x811C9DC5,
//   `stw r3,0x1C(r31)` TU1 0x823FE580 / disc 0x8257B188), +0x24 step, +0x28 countdown, +0x2C last clock.
// Its update (TU1 sub_8218C9C0 / disc sub_8218C750, r31 the box) is a three-step calibration 500 ms
// apart (flt_8209BEC4 / flt_8209BF0C = 500): step 0 sets both meters to 100; step 1 stores 100 x the
// scale up the element chain (`bl sub_82425850` TU1 0x8218CAD0 / disc `bl sub_823F7CE8` 0x8218C860)
// as the max and sets the meters to 0; step 2 stores the same measure as the min. Our headless
// presentation plays no meter track, so both measures read the authored chain (Subtitles 174.3 x 90
// where the 360 measures 174.3..827.925 x 90..150). Godot plays the document and states each box's
// range (Engine_UiTextBoxFit.Extents, `HudBox:` from GameUi), and the three hooks below take it:
//   wait  step 1's entry: a box with no statement holds step 1 and re-arms the 500 ms countdown
//         (`addi r11,r1,0x50` TU1 0x8218CAB4 / disc 0x8218C844, true -> TU1 0x8218CBD8 / disc 0x8218C968)
//   max   `stfs f13,0x18(r31)` / `stfs f0,0x14(r31)` TU1 0x8218CB00/04, disc 0x8218C890/94
//   min   `stfs f13,0x10(r31)` / `stfs f0,0xC(r31)`  TU1 0x8218CBCC/D0, disc 0x8218C95C/60
// Each store hook runs before the first of its pair with f0 = x and f13 = y and replaces both.
// The readers take the first component filed under a name (`sub_823FE740`: entry [0] of registry [5]'s
// list, +20/+24), so a name is stated once, from the element the BoxName registry answers first.
#include <atomic>
#include <cstdint>
#include <cstdlib>
#include <mutex>
#include <string>
#include <unordered_map>

#include <rex/logging.h>

#include "vfs_hooks_private.h"
#include "core/guest_state.h"
#include "hooks/ppc_externs.h"

extern "C" uint8_t* RefiiGuestBase(void);

namespace {

constexpr uint32_t kBoxMeterX = 0x1Cu;
constexpr uint32_t kFnvBasis = 0x811C9DC5u;
constexpr uint32_t kFnvPrime = 16777619u;

struct Extent {
  float min_x = 0.0f, min_y = 0.0f, max_x = 0.0f, max_y = 0.0f;
};

std::mutex g_mutex;
/// Godot's statement per box, keyed by the box's own +0x1C: FNV1(name + "X").
std::unordered_map<uint32_t, Extent> g_extents;
std::atomic<uint64_t> g_waits{0};

bool Plausible(uint32_t value) { return value >= 0x10000u && value < 0xC0000000u; }

bool Milestone(uint64_t n) { return n <= 8u || (n & (n - 1u)) == 0u; }

/// `Fnv1HashWithBasis` (TU1 0x823FE57C's callee): h = h * 16777619 ^ byte, over the name then "X".
uint32_t MeterXHash(const std::string& name) {
  uint32_t h = kFnvBasis;
  for (const char c : name + "X") {
    h = (h * kFnvPrime) ^ static_cast<uint8_t>(c);
  }
  return h;
}

/// The box's statement by its +0x1C, or false.
bool StatedFor(uint32_t box, Extent* out, uint32_t* key) {
  uint8_t* base = RefiiGuestBase();
  if (base == nullptr || !Plausible(box)) {
    return false;
  }
  *key = refii::vfs::LoadGuestU32(base, box + kBoxMeterX);
  std::lock_guard<std::mutex> lock(g_mutex);
  const auto it = g_extents.find(*key);
  if (it == g_extents.end()) {
    return false;
  }
  *out = it->second;
  return true;
}

}  // namespace

/// `HudBox:<name>:<min x>:<min y>:<max x>:<max y>` (GameUi.StateHudBoxes).
void refii::vfs::StateHudBox(const std::string& body) {
  std::string fields[5];
  size_t at = 0;
  for (int i = 0; i < 5; ++i) {
    const size_t colon = body.find(':', at);
    if ((i < 4) == (colon == std::string::npos)) {
      REXLOG_WARN("Refii HUD boxes: 'HudBox:{}' is not name:minx:miny:maxx:maxy; dropped", body);
      return;
    }
    fields[i] = body.substr(at, colon == std::string::npos ? std::string::npos : colon - at);
    at = colon + 1u;
  }
  Extent e;
  e.min_x = std::strtof(fields[1].c_str(), nullptr);
  e.min_y = std::strtof(fields[2].c_str(), nullptr);
  e.max_x = std::strtof(fields[3].c_str(), nullptr);
  e.max_y = std::strtof(fields[4].c_str(), nullptr);
  const uint32_t key = MeterXHash(fields[0]);
  {
    std::lock_guard<std::mutex> lock(g_mutex);
    g_extents[key] = e;
  }
  const std::string& name = fields[0];
  REXLOG_INFO("Refii HUD boxes: Godot states '{}' (0x{:08X}) min ({:.7g}, {:.7g}) max ({:.7g}, {:.7g})", name, key,
              e.min_x, e.min_y, e.max_x, e.max_y);
}

/// Step 1's entry: true holds the box on step 1 for another 500 ms until Godot has stated it.
bool RefiiHudBoxAwaitsStatement(PPCRegister& r31) {
  Extent e;
  uint32_t key = 0u;
  if (StatedFor(r31.u32, &e, &key)) {
    return false;
  }
  const uint64_t n = ++g_waits;
  if (Milestone(n)) {
    REXLOG_INFO("Refii HUD boxes: box 0x{:08X} (0x{:08X}) waits for Godot's range (#{})", r31.u32, key, n);
  }
  return true;
}

void RefiiHudBoxMaxStated(PPCRegister& r31, PPCRegister& f13, PPCRegister& f0) {
  Extent e;
  uint32_t key = 0u;
  if (!StatedFor(r31.u32, &e, &key)) {
    return;
  }
  REXLOG_INFO("Refii HUD boxes: box 0x{:08X} (0x{:08X}) max ({:.7g}, {:.7g}) -> ({:.7g}, {:.7g})", r31.u32, key,
              f0.f64, f13.f64, e.max_x, e.max_y);
  f0.f64 = e.max_x;
  f13.f64 = e.max_y;
}

void RefiiHudBoxMinStated(PPCRegister& r31, PPCRegister& f13, PPCRegister& f0) {
  Extent e;
  uint32_t key = 0u;
  if (!StatedFor(r31.u32, &e, &key)) {
    return;
  }
  REXLOG_INFO("Refii HUD boxes: box 0x{:08X} (0x{:08X}) min ({:.7g}, {:.7g}) -> ({:.7g}, {:.7g})", r31.u32, key,
              f0.f64, f13.f64, e.min_x, e.min_y);
  f0.f64 = e.min_x;
  f13.f64 = e.min_y;
}
