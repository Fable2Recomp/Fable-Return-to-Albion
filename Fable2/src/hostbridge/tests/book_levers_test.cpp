// The item books' row levers (gui_screen_stub_book_levers.cpp) run as the pump runs them, with the guest
// calls they make recorded instead of made.
#include <cstdint>
#include <cstdio>
#include <initializer_list>
#include <string>
#include <vector>

#include "core/guest_state.h"
#include "core/refii_mod.h"
#include "hooks/gui_screen_stub_support.h"
#include "hooks/gui_screen_stubs.h"

namespace {

using Steps = std::vector<std::string>;

constexpr uint32_t kItemsScreen = 15u;
constexpr uint32_t kClothingScreen = 16u;
constexpr uint32_t kItemsHandler = 0x10000u;
constexpr uint32_t kClothingHandler = 0x20000u;
constexpr uint32_t kList = 0x18u;
constexpr uint32_t kListVtable = 0x30000u;
constexpr uint32_t kPopulateSlot = 4u;
constexpr uint32_t kPopulate = 0x38000u;
constexpr uint32_t kMemory = 0x40000u;
constexpr uint32_t kTicket = 3u;
constexpr uint32_t kRecord = 0x42u;

int g_failures = 0;
uint32_t g_screen_up = 0u;
bool g_joiner = false;
bool g_clothing_takes = true;
Steps g_steps;

void Require(bool condition, const char* what) {
  if (!condition) {
    std::fprintf(stderr, "FAILED: %s\n", what);
    ++g_failures;
  }
}

std::string Populate(uint32_t handler) { return "populate " + std::to_string(handler + kList); }

void RunPopulate(PPCContext& ctx, uint8_t*) { g_steps.push_back("populate " + std::to_string(ctx.r3.u32)); }

/// One lever with `screen_up` standing; what it ran, in order.
Steps Lever(uint32_t screen_up, bool clothing, const char* verb, uint32_t value = kRecord) {
  g_screen_up = screen_up;
  g_steps.clear();
  std::vector<uint8_t> memory(kMemory);
  refii::mods::StoreU32(memory.data(), kItemsHandler + kList, kListVtable);
  refii::mods::StoreU32(memory.data(), kClothingHandler + kList, kListVtable);
  refii::mods::StoreU32(memory.data(), kListVtable + kPopulateSlot, kPopulate);
  PPCContext ctx{};
  refii::vfs::DispatchItemLever(ctx, memory.data(), clothing, 1u, verb, kTicket, value);
  return g_steps;
}

/// The worn marks come from the list's populate, and the host reads a list only once it is settled.
void TestEveryChangeOfClothesRestatesTheList() {
  const Steps restated = {"list 16", Populate(kClothingHandler), "settle", "list back"};
  for (const char* verb : {"wear", "outfit", "remove"}) {
    Steps expected = {std::string("clothing ") + verb};
    expected.insert(expected.end(), restated.begin(), restated.end());
    Require(Lever(kClothingScreen, true, verb) == expected, verb);
  }
}

void TestADyeKeepsTheDyeTargets() {
  Require(Lever(kClothingScreen, true, "dye2") == Steps{"clothing dye2"}, "a dye leaves the list alone");
}

void TestTheDirectInventoryCallRestatesTheListToo() {
  const Steps tail = {"list 16", Populate(kClothingHandler), "settle", "list back"};

  g_clothing_takes = false;
  Steps refused = {"clothing outfit", "inventory outfit:66"};
  refused.insert(refused.end(), tail.begin(), tail.end());
  Require(Lever(kClothingScreen, true, "outfit") == refused, "an outfit the clothing screen refuses");
  g_clothing_takes = true;

  g_joiner = true;
  Steps joiner = {"inventory unequip:91"};
  joiner.insert(joiner.end(), tail.begin(), tail.end());
  Require(Lever(kClothingScreen, true, "remove", 91u) == joiner, "an online joiner's remove");
  g_joiner = false;
}

void TestAnItemUsedRestatesTheItemsList() {
  const Steps expected = {"inventory use:66", "list 15", Populate(kItemsHandler), "settle", "list back"};
  Require(Lever(kItemsScreen, false, "use") == expected, "an item used");
}

void TestNoListIsRestatedOnAnotherScreen() {
  Require(Lever(0u, true, "wear") == Steps{"clothing wear"}, "the clothing screen is gone");
}

}  // namespace

extern "C" void rex_lhGuiManager_FindScreenHandler(PPCContext&, uint8_t*) {}

namespace refii::vfs {
inline namespace detail {

PPCFunc* FindGuestFunction(uint32_t address) { return address == kPopulate ? RunPopulate : nullptr; }

bool SafeInvokeGuestCall(PPCFunc* fn, PPCContext& ctx, uint8_t* base) {
  fn(ctx, base);
  return true;
}

}  // namespace detail

bool IsCoopJoiner(uint8_t*) { return g_joiner; }

bool DispatchClothing(PPCContext&, uint8_t*, uint32_t, const std::string& verb, uint32_t, uint32_t) {
  g_steps.push_back("clothing " + verb);
  return g_clothing_takes;
}

bool DispatchInventoryAction(PPCContext&, uint8_t*, const std::string& body, int32_t, uint32_t) {
  g_steps.push_back("inventory " + body);
  return true;
}

ListedHeroScope::ListedHeroScope(uint8_t*, uint32_t screen) { g_steps.push_back("list " + std::to_string(screen)); }
ListedHeroScope::~ListedHeroScope() { g_steps.push_back("list back"); }

namespace stub {

uint32_t ScreenHandler(PPCContext&, uint8_t*, uint32_t, uint32_t screen, uint32_t) {
  return screen == kItemsScreen ? kItemsHandler : kClothingHandler;
}

uint32_t CallSlot(PPCContext&, uint8_t*, uint32_t, uint32_t, uint32_t, std::initializer_list<uint32_t>) { return 0u; }

uint32_t Call(PPCContext&, uint8_t*, uint32_t, uint32_t, std::initializer_list<uint32_t>) { return 0u; }
Scratch Claim(const PPCContext&) { return Scratch{0x8000u, 0x9000u}; }
bool Plausible(uint32_t at) { return at != 0u; }
uint32_t Gui(uint8_t*) { return 0u; }
uint32_t BookPresentation(uint8_t*) { return 0u; }
void RunMenuLua(PPCContext&, uint8_t*, uint32_t, uint32_t, const char*, uint32_t) {}

}  // namespace stub
}  // namespace refii::vfs

extern "C" {

uint32_t refii_bridge_stated_screen_now(void) { return g_screen_up; }
void refii_bridge_menu_settle(void) { g_steps.push_back("settle"); }
int32_t refii_guest_build(void) { return 0; }
uint32_t refii_guest_address(uint32_t tu1_address) { return tu1_address; }
uint16_t refii_bridge_log_register_category(const char*) { return 0u; }
int32_t refii_bridge_log_should(uint16_t, int32_t) { return 0; }
void refii_bridge_log_write(uint16_t, int32_t, const char*, int32_t, const char*, const char*, size_t) {}

}

int main() {
  TestEveryChangeOfClothesRestatesTheList();
  TestADyeKeepsTheDyeTargets();
  TestTheDirectInventoryCallRestatesTheListToo();
  TestAnItemUsedRestatesTheItemsList();
  TestNoListIsRestatedOnAnotherScreen();
  if (g_failures != 0) {
    std::fprintf(stderr, "refii_book_levers_test: %d failure(s)\n", g_failures);
    return 1;
  }
  std::printf("refii_book_levers_test: ok\n");
  return 0;
}
