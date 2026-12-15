// Our per-entity sections beside a save (Fable2/src/vfs/include/core/entity_save_sections.h): the wrap
// around the game's entity serializer is the game's call alone while no part is registered, so the
// game's bytes are exactly what it writes without the wrap; a part's bytes go into a section of ours
// and nowhere else; sections read back as written, a part whose taker is absent is kept, and the
// give-back runs once per build of an entity.
// Build: c++ -std=c++20 -I Fable2/src/vfs/include tools/tests/entity_save_sections_test.cpp && ./a.out

#include <cassert>
#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

#include "core/entity_save_sections.h"

using namespace refii::saves;

namespace {

// A stand-in for the game's serializer: what it writes for an entity into the archive.
struct Entity {
  uint32_t game = 0, editor = 0;
  std::vector<uint32_t> records;  // what the game writes of it
};

void GameSerializer(const Entity& entity, Bytes& archive) {
  for (uint32_t v : {entity.game, entity.editor}) {
    for (int i = 0; i < 4; ++i) archive.push_back(static_cast<uint8_t>(v >> (8 * i)));
  }
  for (uint32_t record : entity.records) {
    for (int i = 0; i < 4; ++i) archive.push_back(static_cast<uint8_t>(record >> (8 * i)));
  }
}

}  // namespace

int main() {
  const std::vector<Entity> world = {{1u, 0u, {0x10u, 0x20u}}, {7u, 3u, {0x30u}}, {9u, 9u, {}}};

  // INERT: no part registered. The archive the game writes through the wrap is the archive it writes
  // without it, byte for byte, and nothing is taken.
  {
    Bytes plain, wrapped;
    for (const Entity& e : world) GameSerializer(e, plain);
    int calls = 0;
    for (const Entity& e : world) {
      bool took = false, after = false;
      const Section taken = WrapWrite(
          0u, [&](size_t, Section&) { took = true; }, [&] { ++calls; GameSerializer(e, wrapped); },
          [&](size_t) { after = true; });
      assert(taken.empty() && !took && !after);
    }
    assert(calls == static_cast<int>(world.size()));
    assert(wrapped == plain);
  }

  // A part takes a record of ours out for the length of the call and puts it back after: the game
  // writes without it, the record lives on in play, and its bytes are in the section.
  {
    Entity hero{1u, 0u, {0x10u, 0xBEEFu, 0x20u}};
    const uint32_t ours = 0xBEEFu;
    Bytes archive, expected;
    GameSerializer(Entity{1u, 0u, {0x10u, 0x20u}}, expected);
    std::vector<uint32_t> before = hero.records;
    const Section taken = WrapWrite(
        1u,
        [&](size_t, Section& out) {
          std::erase(hero.records, ours);
          out[Tag("TEST")] = Bytes{0xEF, 0xBE, 0, 0};
        },
        [&] { GameSerializer(hero, archive); }, [&](size_t) { hero.records = before; });
    assert(archive == expected);
    assert(hero.records == before);
    assert(taken.size() == 1u && taken.at(Tag("TEST")) == (Bytes{0xEF, 0xBE, 0, 0}));
  }

  // The owner of a section: the save's own hero by role, player two's hero beside their own save (or
  // written whole on the online host), everything else this save's world by UniqueID.
  {
    static_assert(OwnerOf(kSaveHeroKey, false, true).hero && OwnerOf(kSaveHeroKey, false, true).player == 1);
    static_assert(OwnerOf(UniqueKey(44u, 2u), true, true).sink == Sink::kVisitorSave);
    static_assert(OwnerOf(UniqueKey(44u, 2u), true, false).sink == Sink::kSendBuffer);
    // A hero two played on another machine is written whole; every other owner has its records taken out.
    static_assert(!TakesOut(OwnerOf(UniqueKey(2u, 0u), true, false)));
    static_assert(TakesOut(OwnerOf(UniqueKey(2u, 0u), true, true)));
    static_assert(TakesOut(OwnerOf(kSaveHeroKey, false, false)));
    static_assert(TakesOut(OwnerOf(UniqueKey(44u, 2u), false, false)));
    static_assert(!OwnerOf(UniqueKey(44u, 2u), false, true).hero);
    static_assert(OwnerOf(UniqueKey(44u, 2u), false, true).key == UniqueKey(44u, 2u));
    static_assert(WorldKey(true) != WorldKey(false) && HeroKey(true) != HeroKey(false));
  }

  // The blobs read back as written; a blob that does not read is refused whole.
  {
    Sections sections;
    sections[UniqueKey(7u, 3u)][Tag("TEST")] = Bytes{1, 2, 3};
    sections[UniqueKey(7u, 3u)][Tag("MORE")] = Bytes{};
    sections[UniqueKey(0xFFFFFFFFu, 5u)][Tag("TEST")] = Bytes(300, 0xAB);
    const Bytes blob = Encode(sections);
    Sections back;
    assert(Decode(blob.data(), blob.size(), back) && back == sections);
    for (size_t cut = 0; cut < blob.size(); ++cut) {
      Sections partial{{1u, {}}};
      assert(!Decode(blob.data(), cut, partial));
      assert(partial.size() == 1u);  // untouched
    }
    Section hero{{Tag("TEST"), Bytes{9}}};
    Section heroBack;
    const Bytes heroBlob = EncodeHero(hero);
    assert(DecodeHero(heroBlob.data(), heroBlob.size(), heroBack) && heroBack == hero);
    const Bytes none = Encode({});
    assert(Decode(none.data(), none.size(), back) && back.empty());
  }

  // A capture replaces the registered parts' bytes and keeps a part nobody registered now.
  {
    Section held{{Tag("OLDM"), Bytes{1}}, {Tag("TEST"), Bytes{2}}};
    Capture(held, Section{{Tag("TEST"), Bytes{3}}}, {Tag("TEST")});
    assert(held.at(Tag("OLDM")) == Bytes{1} && held.at(Tag("TEST")) == Bytes{3});
    Capture(held, Section{}, {Tag("TEST")});
    assert(held.size() == 1u && held.contains(Tag("OLDM")));
  }

  // Give-back once per build: asked twice, given once; built again or loaded again, given again.
  {
    GivenMarks marks;
    assert(marks.First(0x40001000u, 5u));
    assert(!marks.First(0x40001000u, 5u));
    marks.Rebuilt(0x40001000u);
    assert(marks.First(0x40001000u, 5u));
    marks.NewEpoch();
    assert(marks.First(0x40001000u, 5u));
    assert(marks.First(0x40002000u, 5u));
  }

  std::puts("entity_save_sections: ok");
  return 0;
}
