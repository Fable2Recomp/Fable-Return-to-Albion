/**
 * @file        rexcodegen/disasm.cpp
 * @brief       PPC disassembly implementation
 *
 * @copyright   Copyright (c) 2026 Tom Clay <tomc@tctechstuff.com>
 *              All rights reserved.
 *
 * @license     BSD 3-Clause License
 *              See LICENSE file in the project root for full license text.
 */

#include "disasm.h"

namespace rex::codegen::ppc {

int Disassemble(const void* code, size_t size, uint64_t base, ppc_insn& out) {
  if (size < 4) {
    return 0;
  }

  const auto* bytes = static_cast<const uint8_t*>(code);
  const uint32_t word = uint32_t{bytes[0]} << 24 | uint32_t{bytes[1]} << 16 |
                        uint32_t{bytes[2]} << 8 | uint32_t{bytes[3]};
  ppc_decode(word, base, out);
  return 4;
}

int Disassemble(const void* code, uint64_t base, ppc_insn* out, size_t nOut) {
  for (size_t i = 0; i < nOut; i++) {
    Disassemble(static_cast<const uint32_t*>(code) + i, base, out[i]);
  }
  return static_cast<int>(nOut) * 4;
}

}  // namespace rex::codegen::ppc
