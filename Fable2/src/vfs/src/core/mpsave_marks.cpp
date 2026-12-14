// refii — THE OWNERSHIP MARKS (rules and keys: core/mpsave_marks_rule.h). Written where the game states the
// event — its buy and sale (hooks/src/property_hooks.cpp, CECPlayerProperties_Buy TU1 0x828D0080 / disc
// 0x828AF6D0, the script grant, CECPlayerProperties_Sell 0x828D0B78 / 0x828B01C8) and its marriage, divorce
// and widowing (mod_events.cpp, CECPlayerFamily_Marry 0x827AEFD8 / 0x82824C38, FinishDivorcing 0x827B2F90 /
// 0x82828CA0, Widow 0x827B5DF8 / 0x8282BB08) — never from a scan at save time. Here, in refii_vfs's core,
// because the payload's hooks and the host bridge both link it.

#include <cstdint>
#include <cstring>
#include <string>

#include "core/mpsave_marks_rule.h"
#include "core/payload_bridge_fable2.h"

namespace {

using namespace refii::mpsave;

/// A world mark in player one's store, or none.
Mark Read(const std::string& key) {
  char text[64] = {};
  const int32_t length = refii_bridge_player_get_text(1, key.c_str(), key.size(), text, sizeof(text));
  return length > 0 ? ParseMark(std::string_view(text, static_cast<size_t>(length))) : Mark{};
}

void Write(int32_t player, const std::string& key, const std::string& text) {
  refii_bridge_player_write_text(player, key.c_str(), key.size(), text.c_str(), text.size(), 1);
}

/// The visitor's own list of what it owns in this world (decision D10), and its name here (the owner named
/// while absent: its stated `refii.heroname`, core/coop_estate_owner.cpp).
void VisitorSide(uint64_t id, uint64_t uid, int32_t kind) {
  const uint64_t host = refii_bridge_hero_id(1);
  if (host != 0u) {
    const std::string owns = OwnsKey(host, uid);
    refii_bridge_player_write(2, owns.c_str(), owns.size(), static_cast<float>(kind), 0, 1);
  }
  char name[256] = {};
  constexpr char kName[] = "refii.heroname";
  const int32_t length = refii_bridge_player_get_text(2, kName, std::strlen(kName), name, sizeof(name));
  if (length > 0) {
    Write(1, VisitorNameKey(id), std::string(name, static_cast<size_t>(length)));
  }
}

}  // namespace

extern "C" void refii_mpsave_property_changed(int32_t player, uint64_t uid, int32_t owned, int32_t price) {
  if (uid == 0u) {
    return;
  }
  const uint64_t id = player == 2 ? refii_bridge_hero_id(2) : 0u;
  const std::string key = ClaimKey(uid);
  switch (ClaimOnProperty(player, id, owned != 0)) {
    case ClaimChange::kSet:
      Write(1, key, MarkText(id, price));
      VisitorSide(id, uid, 1);
      break;
    case ClaimChange::kClear: {
      const Mark had = Read(key);
      if (had.id == 0u) {
        break;
      }
      Write(1, key, std::string());
      if (player == 2 && had.id == id) {
        VisitorSide(id, uid, 0);
      }
      break;
    }
    case ClaimChange::kKeep:
      break;
  }
}

extern "C" uint64_t refii_mpsave_absent_claimant(uint64_t uid, int32_t present_owner) {
  if (uid == 0u) {
    return 0u;
  }
  const std::string key = ClaimKey(uid);
  const Mark claim = Read(key);
  if (claim.id == 0u) {
    return 0u;
  }
  if (present_owner == 1) {
    // The game's file wins: hero one's list holds it (bought in a stock game); the claim goes and the
    // visitor is owed what they paid, given when they are back (RefiiPropertyPayOwed).
    Write(1, key, std::string());
    if (claim.price > 0) {
      refii_bridge_owed_add(claim.id, claim.price);
    }
    return 0u;
  }
  return present_owner == 0 ? AbsentClaimant(claim.id, refii_bridge_hero_id(1), refii_bridge_hero_id(2)) : 0u;
}

extern "C" int32_t refii_mpsave_visitor_name(uint64_t id, char* out, uint32_t capacity) {
  if (id == 0u || out == nullptr || capacity == 0u) {
    return 0;
  }
  const std::string key = VisitorNameKey(id);
  const int32_t length = refii_bridge_player_get_text(1, key.c_str(), key.size(), out, capacity);
  return length > 0 ? length : 0;
}

extern "C" void refii_mpsave_spouse_changed(int32_t player, uint64_t villager, int32_t married) {
  if (villager == 0u) {
    return;
  }
  const std::string key = SpouseKey(villager);
  const uint64_t id = player == 2 ? refii_bridge_hero_id(2) : 0u;
  if (married != 0 && id != 0u) {
    Write(1, key, MarkText(id, 0));
    VisitorSide(id, villager, 2);
    return;
  }
  const Mark had = Read(key);
  if (had.id != 0u && (player == 1 || had.id == id)) {
    Write(1, key, std::string());
    if (player == 2) {
      VisitorSide(id, villager, 0);
    }
  }
}

extern "C" int32_t refii_mpsave_may_marry(int32_t player, uint64_t villager) {
  const uint64_t marrier = player == 1 || player == 2 ? refii_bridge_hero_id(player) : 0u;
  return MarryAllowed(Read(SpouseKey(villager)).id, marrier) ? 1 : 0;
}
