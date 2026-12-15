// c++ -std=c++20 -Wall -Wextra -Werror -I Fable2/src/vfs/include tools/tests/visit_record_rule_test.cpp
#include <cstdio>
#include <cstdlib>
#include <vector>

#include "core/visit_record_rule.h"

using namespace refii::visit;

#define CHECK(x)                                                   \
  do {                                                             \
    if (!(x)) {                                                    \
      std::fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #x); \
      std::exit(1);                                                \
    }                                                              \
  } while (0)

int main() {
  // FNV-1a 64: the empty file has no digest, the reference value for "a".
  static_assert(Digest(nullptr, 0u) == 0u);
  constexpr uint8_t kA[] = {'a'};
  static_assert(Digest(kA, 1u) == 0xAF63DC4C8601EC8Cull);

  const std::vector<uint8_t> archive = {0x78, 0x9C, 1, 2, 3};
  const std::vector<uint8_t> blob = Encode(0x0102030405060708ull, archive);
  CHECK(blob.size() == kHeader + archive.size());
  CHECK(blob[0] == 'R' && blob[1] == 'V' && blob[2] == 'R' && blob[3] == '1');
  CHECK(blob[4] == 0x08 && blob[11] == 0x01);

  Record record;
  CHECK(Decode(blob.data(), blob.size(), record));
  CHECK(record.digest == 0x0102030405060708ull && record.archive == archive);

  // Not a record: too short, wrong magic, no digest, no archive.
  Record none;
  CHECK(!Decode(blob.data(), kHeader, none));
  std::vector<uint8_t> wrong = blob;
  wrong[3] = '2';
  CHECK(!Decode(wrong.data(), wrong.size(), none));
  const std::vector<uint8_t> undigested = Encode(0u, archive);
  CHECK(!Decode(undigested.data(), undigested.size(), none));
  CHECK(!Decode(nullptr, 0u, none));

  // Read only against the mainsave.bin it was taken against.
  static_assert(Applies(5u, 5u) && !Applies(5u, 6u) && !Applies(0u, 0u));

  // Hero scope: it travels with the visitor's store, never the host's world.
  static_assert(refii::players::ScopeOf(kKey) == refii::players::StoreScope::kHero);

  std::puts("visit_record_rule: ok");
  return 0;
}
