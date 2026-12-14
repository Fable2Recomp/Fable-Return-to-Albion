// c++ -std=c++20 -Wall -Wextra -Werror -I Fable2/src/vfs/include tools/tests/mpsave_dog_rule_test.cpp
#include <cstdio>
#include <cstdlib>

#include "core/mpsave_dog_rule.h"

using namespace refii::mpsave;

#define CHECK(x)                                              \
  do {                                                        \
    if (!(x)) {                                               \
      std::fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #x); \
      std::exit(1);                                           \
    }                                                         \
  } while (0)

int main() {
  static_assert(kDogVisitKey == "refii.dog.visit");

  // A second visit seeded from the older save never lowers what the first one brought home.
  DogRecord first{3, 2, {0x10u, 0x20u}};
  DogRecord second{1, 4, {0x20u, 0x30u, 0u}};
  const DogRecord merged = MergeDog(first, second);
  CHECK(merged.sniffing == 3 && merged.combat == 4);
  CHECK((merged.tricks == std::vector<uint32_t>{0x10u, 0x20u, 0x30u}));
  CHECK(MergeDog(DogRecord{}, DogRecord{}).Empty());

  // Given: only what the dog lacks.
  const DogGift gift = GiftFor(merged, 3, 1, {0x20u});
  CHECK(gift.sniffing == 0 && gift.combat == 4);
  CHECK((gift.tricks == std::vector<uint32_t>{0x10u, 0x30u}));
  CHECK(GiftFor(merged, 5, 5, {0x10u, 0x20u, 0x30u}).Empty());

  // The breed: taken only when the dog stands as another than it was made with; a later change replaces an
  // earlier one, a visit that changed none keeps it.
  CHECK(BreedTaken(0xB1u, 0xA0u) == 0xB1u);
  CHECK(BreedTaken(0xA0u, 0xA0u) == 0u);
  CHECK(BreedTaken(0u, 0xA0u) == 0u);
  DogRecord changed{0, 0, {}, 0xB1u};
  CHECK(!changed.Empty());
  CHECK(MergeDog(changed, DogRecord{2, 2, {}, 0u}).breed == 0xB1u);
  CHECK(MergeDog(changed, DogRecord{0, 0, {}, 0xC2u}).breed == 0xC2u);
  CHECK(MergeDog(DogRecord{}, changed).breed == 0xB1u);
  CHECK(BreedFor(changed, 0xA0u) == 0xB1u);
  CHECK(BreedFor(changed, 0xB1u) == 0u);
  CHECK(BreedFor(DogRecord{3, 3, {}, 0u}, 0xA0u) == 0u);

  // The blob round-trips; a damaged one is no record.
  DogRecord bred = merged;
  bred.breed = 0xDEADBEEFu;
  const std::vector<uint8_t> bytes = EncodeDog(bred);
  CHECK(bytes.size() == 20u + 4u * 3u);
  DogRecord back;
  CHECK(DecodeDog(bytes.data(), bytes.size(), back));
  CHECK(back.sniffing == 3 && back.combat == 4 && back.tricks == merged.tricks && back.breed == 0xDEADBEEFu);
  CHECK(!DecodeDog(bytes.data(), bytes.size() - 1u, back));
  std::vector<uint8_t> bad = bytes;
  bad[3] = '3';
  CHECK(!DecodeDog(bad.data(), bad.size(), back));
  CHECK(!DecodeDog(nullptr, 0u, back));

  // A record written before the breed (RDV1) still reads, with no breed.
  const std::vector<uint8_t> v1 = {'R', 'D', 'V', '1', 3, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0, 0x10, 0, 0, 0};
  CHECK(DecodeDog(v1.data(), v1.size(), back));
  CHECK(back.sniffing == 3 && back.combat == 4 && back.breed == 0u && back.tricks == std::vector<uint32_t>{0x10u});
  CHECK(!DecodeDog(v1.data(), v1.size() - 4u, back));

  // The tricks stop at the cap.
  DogRecord many;
  for (uint32_t i = 1; i <= kDogMaxTricks + 10u; ++i) many = MergeDog(many, DogRecord{0, 0, {i}});
  CHECK(many.tricks.size() == kDogMaxTricks);

  std::puts("mpsave_dog_rule: ok");
  return 0;
}
