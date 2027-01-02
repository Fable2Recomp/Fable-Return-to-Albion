// A page fill's element writes (page_fills_stated.cpp) with the guest's element lookup standing in: what the
// fill's statement names.
#include <cstdint>
#include <cstdio>
#include <map>
#include <string>
#include <utility>
#include <vector>

#include "core/guest_state.h"
#include "core/gui_native_calls.h"
#include "core/refii_mod.h"
#include "hooks/page_fills_stated.h"
#include "hooks/ppc_externs.h"

REX_EXTERN(rex_lhGuiElement_FindByName);
REX_EXTERN(rex_lhGuiElement_Resolve);
REX_EXTERN(rex_lhGuiElement_SetShown);

namespace {

constexpr uint32_t kPresentation = 0x9000u;
constexpr uint32_t kRoot = 0x1000u;
constexpr uint32_t kHandle = 0x500u;
const std::string kList = "Foreground.Book.Renown";

int g_failures = 0;
std::map<uint32_t, std::string> g_strings;
std::map<std::pair<uint32_t, std::string>, uint32_t> g_children;
uint32_t g_next_element = 0x2000u;
std::vector<std::string> g_posted;

void Require(bool condition, const char* what) {
  if (!condition) {
    std::fprintf(stderr, "FAILED: %s\n", what);
    ++g_failures;
  }
}

uint32_t Child(uint32_t parent, const std::string& name) {
  uint32_t& element = g_children[{parent, name}];
  if (element == 0u) {
    element = g_next_element;
    g_next_element += 0x10u;
  }
  return element;
}

uint32_t Resolve(const std::string& name, uint32_t parent) {
  PPCContext ctx{};
  g_strings[kHandle] = name;
  ctx.r3.u64 = kHandle;
  ctx.r4.u64 = parent;
  ctx.r5.u64 = kPresentation;
  rex_lhGuiElement_Resolve(ctx, nullptr);
  return ctx.r3.u32;
}

uint32_t FindByName(const std::string& name) {
  PPCContext ctx{};
  g_strings[kHandle] = name;
  ctx.r3.u64 = kHandle;
  ctx.r4.u64 = kPresentation;
  rex_lhGuiElement_FindByName(ctx, nullptr);
  return ctx.r3.u32;
}

void Show(uint32_t element, bool on) {
  PPCContext ctx{};
  ctx.r3.u64 = element;
  ctx.r4.u64 = kPresentation;
  ctx.r5.u64 = on ? 1u : 0u;
  rex_lhGuiElement_SetShown(ctx, nullptr);
}

using Said = std::vector<std::string>;

Said Close() {
  g_posted.clear();
  refii::vfs::ClosePageFill(0u);
  return g_posted;
}

void TestAnElementBelowAFoundParentIsNamedByBoth() {
  refii::vfs::OpenPageFill(17u, "pages");
  const uint32_t list = Resolve(kList, 0u);
  Show(Resolve("BlowkissValueOn", list), false);
  Require(Close() == Said{"17", "pages", "0", "shown", kList + ".BlowkissValueOn", "0"}, "a child of a found parent");
  Require(refii::vfs::LastPageFillClosed().unnamed == 0u, "nothing is left unnamed");
}

void TestTheWalksOwnCallsNameNothing() {
  refii::vfs::OpenPageFill(17u, "pages");
  Resolve(kList, 0u);
  Show(Child(Child(kRoot, "Foreground"), "Book"), true);
  Require(Close().empty(), "an element only passed on the way");
  Require(refii::vfs::LastPageFillClosed().unnamed == 1u, "and is counted as unnamed");
}

void TestAnElementBelowAnUnknownParentHasNoPath() {
  refii::vfs::OpenPageFill(17u, "pages");
  Show(Resolve("BlowkissValueOn", kRoot), false);
  Require(Close().empty(), "a child of a parent the fill did not find");
}

void TestTheFinderByFullNameStillNames() {
  refii::vfs::OpenPageFill(22u, "front");
  Show(FindByName("Foreground.ShopName"), true);
  Require(Close() == Said{"22", "front", "0", "shown", "Foreground.ShopName", "1"}, "a full name");
}

}  // namespace

extern "C" {

void __imp__rex_lhGuiElement_Resolve(PPCContext& ctx, uint8_t* base) {
  std::string name = g_strings[ctx.r3.u32];
  uint32_t at = ctx.r4.u32 != 0u ? ctx.r4.u32 : kRoot;
  const size_t dot = name.find('.');
  if (dot == std::string::npos) {
    ctx.r3.u64 = Child(at, name);
    return;
  }
  const uint32_t handle = ctx.r3.u32 + 8u;
  for (const std::string& part : {name.substr(0, dot), name.substr(dot + 1u)}) {
    g_strings[handle] = part;
    ctx.r3.u64 = handle;
    ctx.r4.u64 = at;
    rex_lhGuiElement_Resolve(ctx, base);
    at = ctx.r3.u32;
  }
}

void __imp__rex_lhGuiElement_FindByName(PPCContext& ctx, uint8_t* base) {
  ctx.r5.u64 = ctx.r4.u64;
  ctx.r4.u64 = 0u;
  rex_lhGuiElement_Resolve(ctx, base);
}

#define NOTHING(name) \
  void __imp__##name(PPCContext&, uint8_t*) {}
NOTHING(rex_lhGuiElement_SetShown)
NOTHING(rex_lhGuiElement_SetOpacity)
NOTHING(rex_lhGuiElement_SetTextColour)
NOTHING(rex_lhGuiElement_SetQuadColour)
NOTHING(rex_lhGuiElement_SetTextureHash)
NOTHING(rex_lhGuiElement_SetRotation)
NOTHING(rex_lhGuiElement_GoToSlide)
NOTHING(rex_lhGuiElement_GetPosition)
NOTHING(rex_lhGuiElement_SetPosition)
NOTHING(rex_lhGuiShopFrontPage_Fill)
NOTHING(rex_lhUpgradeableFurniture_Card)
NOTHING(rex_lhGuiRealEstatePage1_Fill)
NOTHING(rex_lhGuiRealEstatePage2_Fill)
#undef NOTHING

void refii_bridge_post_gui_native_call(const uint8_t* data, size_t length) {
  refii::vfs::GuiNativeCall call;
  Require(refii::vfs::blob::ReadCall(data, length, call), "a readable statement");
  for (const refii::vfs::GuiNativeArgument& argument : call.arguments) {
    g_posted.push_back(argument.text);
  }
}

int32_t refii_guest_build(void) { return 0; }
uint32_t refii_guest_address(uint32_t tu1_address) { return tu1_address; }
int32_t refii_bridge_rex_has_function(uint32_t) { return 0; }
void* refii_bridge_rex_resolve_indirect_function(uint32_t) { return nullptr; }
uint16_t refii_bridge_log_register_category(const char*) { return 0u; }
int32_t refii_bridge_log_should(uint16_t, int32_t) { return 0; }
void refii_bridge_log_write(uint16_t, int32_t, const char*, int32_t, const char*, const char*, size_t) {}

}

namespace refii::vfs {

inline namespace detail {

std::string ReadGuestLhString(uint8_t*, uint32_t handle) { return g_strings[handle]; }
uint32_t CallLhMalloc(PPCContext&, uint8_t*, uint32_t) { return 0u; }
uint8_t LoadGuestU8(uint8_t*, uint32_t) { return 0u; }
uint32_t LoadGuestU32(uint8_t*, uint32_t) { return 0u; }
void StoreGuestU32(uint8_t*, uint32_t, uint32_t) {}

}  // namespace detail

}  // namespace refii::vfs

int main() {
  TestAnElementBelowAFoundParentIsNamedByBoth();
  TestTheWalksOwnCallsNameNothing();
  TestAnElementBelowAnUnknownParentHasNoPath();
  TestTheFinderByFullNameStillNames();
  if (g_failures != 0) {
    std::fprintf(stderr, "refii_page_fills_test: %d failure(s)\n", g_failures);
    return 1;
  }
  std::printf("refii_page_fills_test: ok\n");
  return 0;
}
