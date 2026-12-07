#include "fable3_presented_game.h"

#include <atomic>

namespace {

std::atomic<uint32_t> g_presented_game{0u};

}  // namespace

extern "C" {

uint32_t refiii_presented_game(void) { return g_presented_game.load(std::memory_order_acquire); }

void refiii_presented_game_made_current(uint32_t game) {
  g_presented_game.store(game, std::memory_order_release);
}

void refiii_presented_game_destroyed(uint32_t game) {
  uint32_t expected = game;
  g_presented_game.compare_exchange_strong(expected, 0u, std::memory_order_acq_rel);
}

}  // extern "C"
