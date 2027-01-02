// The gift book's row fill (gui_screen_stub_gift.cpp) run as the guest runs it, with the guest calls it
// makes recorded instead of made.
#include <cstdint>
#include <cstdio>
#include <initializer_list>
#include <string>
#include <vector>

#include "hooks/gui_screen_stub_support.h"
#include "hooks/page_fills_stated.h"

extern "C" void rex_lhGuiGiftGivingScreen_Update(PPCContext& ctx, uint8_t* base);

namespace {

constexpr uint32_t kHandler = 0x1000u;
constexpr uint32_t kItemPage = kHandler + 0x60u;
constexpr uint32_t kSecondPage = kHandler + 0x140u;
constexpr uint32_t kItemPageFill = 0x829AA588u;
constexpr uint32_t kPageTickSlot = 3u;

int g_failures = 0;
uint32_t g_row = 0u;
bool g_open = false;
std::vector<std::string> g_fill;

void Require(bool condition, const char* what) {
  if (!condition) {
    std::fprintf(stderr, "FAILED: %s\n", what);
    ++g_failures;
  }
}

std::string Line(const char* kind, uint32_t a, uint32_t b) {
  char line[64];
  std::snprintf(line, sizeof(line), "%s %X %X", kind, a, b);
  return line;
}

void Note(const char* kind, uint32_t a, uint32_t b) {
  if (g_open) {
    g_fill.push_back(Line(kind, a, b));
  }
}

/// One Update with `row` highlighted; what it ran inside the row's fill.
std::vector<std::string> Update(uint8_t* base, uint32_t row) {
  g_row = row;
  g_fill.clear();
  PPCContext ctx{};
  ctx.r3.u64 = kHandler;
  rex_lhGuiGiftGivingScreen_Update(ctx, base);
  return g_fill;
}

/// Page 2 has no fill of its own call: the book's tick runs it, and the port drops that tick.
void TestARowFillsBothPages() {
  std::vector<uint8_t> memory(0x10000u);
  const std::vector<std::string> both = {
      Line("open", 25u, 0u),
      Line("call", kItemPageFill, kItemPage),
      Line("slot", kSecondPage, kPageTickSlot),
  };

  std::vector<std::string> first = both;
  first.push_back(Line("close", 0x42u, 0u));
  Require(Update(memory.data(), 0x42u) == first, "a new row fills both pages in one statement");
  Require(Update(memory.data(), 0x42u).empty(), "the same row is not filled again");

  std::vector<std::string> next = both;
  next.push_back(Line("close", 0x43u, 0u));
  Require(Update(memory.data(), 0x43u) == next, "the next row fills both pages again");
}

}  // namespace

namespace refii::vfs {

void OpenPageFill(uint32_t screen, const char* /*scope*/) {
  g_open = true;
  Note("open", screen, 0u);
}

void ClosePageFill(uint32_t key, bool /*restated*/) {
  Note("close", key, 0u);
  g_open = false;
}

bool StatedPausePlayerTwo() { return false; }

ListedHeroScope::ListedHeroScope(uint8_t* /*base*/, uint32_t /*screen*/) {}
ListedHeroScope::~ListedHeroScope() = default;

namespace stub {

OwnerScope::OwnerScope(uint8_t* base, uint32_t screen, bool /*lend_slot*/) : listed_(base, screen) {}
OwnerScope::~OwnerScope() = default;

uint32_t Call(PPCContext&, uint8_t*, uint32_t, uint32_t tu1, std::initializer_list<uint32_t> args) {
  Note("call", tu1, args.size() != 0u ? *args.begin() : 0u);
  return 0u;
}

uint32_t CallSlot(PPCContext&, uint8_t*, uint32_t, uint32_t object, uint32_t slot, std::initializer_list<uint32_t>) {
  Note("slot", object, slot);
  return 0u;
}

void HighlightedRow(PPCContext&, uint8_t*, uint32_t, uint32_t, uint32_t, uint32_t* type, uint32_t* id) {
  *type = 1u;
  *id = g_row;
}

Scratch Claim(const PPCContext&) { return Scratch{0x8000u, 0x9000u}; }
bool Plausible(uint32_t) { return false; }
uint32_t Gui(uint8_t*) { return 0u; }
uint32_t BookPresentation(uint8_t*) { return 0u; }
uint32_t ScreenHandler(PPCContext&, uint8_t*, uint32_t, uint32_t, uint32_t) { return 0u; }
uint32_t TakeOpenerPlayer() { return 0u; }
void MakeString(PPCContext&, uint8_t*, uint32_t, uint32_t, uint32_t, const char*) {}
void DropString(PPCContext&, uint8_t*, uint32_t, uint32_t) {}
void RunMenuLua(PPCContext&, uint8_t*, uint32_t, uint32_t, const char*, uint32_t) {}
void Said(const char*, const char*, uint32_t, uint32_t, uint32_t) {}
void AnswerBox(PPCContext&, uint8_t*, uint32_t, uint32_t, uint32_t) {}
void StateGuiOwner(PPCContext&, uint8_t*, uint32_t, bool) {}
void RestatePurseForPlayerTwo(PPCContext&, uint8_t*, uint32_t, uint32_t, uint32_t, bool) {}

}  // namespace stub
}  // namespace refii::vfs

extern "C" {

uint32_t refii_guest_address(uint32_t tu1_address) { return tu1_address; }
uint32_t refii_mod_component(uint8_t*, uint32_t, uint32_t) { return 0u; }
uint16_t refii_bridge_log_register_category(const char*) { return 0u; }
int32_t refii_bridge_log_should(uint16_t, int32_t) { return 0; }
void refii_bridge_log_write(uint16_t, int32_t, const char*, int32_t, const char*, const char*, size_t) {}

}

int main() {
  TestARowFillsBothPages();
  if (g_failures != 0) {
    std::fprintf(stderr, "refii_gift_screen_test: %d failure(s)\n", g_failures);
    return 1;
  }
  std::printf("refii_gift_screen_test: ok\n");
  return 0;
}
