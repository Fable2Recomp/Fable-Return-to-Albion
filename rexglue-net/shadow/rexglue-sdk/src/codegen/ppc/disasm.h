/**
 * @file        rexcodegen/internal/ppc/disasm.h
 * @brief       PPC disassembler interface
 *
 * @copyright   Copyright (c) 2026 Tom Clay <tomc@tctechstuff.com>
 *              All rights reserved.
 *
 * @license     BSD 3-Clause License
 *              See LICENSE file in the project root for full license text.
 */

#pragma once

#include <cstddef>
#include <cstdint>

#include <ppc_decoder.h>

namespace rex::codegen::ppc {

/**
 * Disassemble a single instruction
 * @param code Big-endian guest bytes
 * @return Number of bytes decoded: 4, or 0 when size is too small
 */
int Disassemble(const void* code, size_t size, uint64_t base, ppc_insn& out);

inline int Disassemble(const void* code, uint64_t base, ppc_insn& out) {
  return Disassemble(code, 4, base, out);
}

int Disassemble(const void* code, uint64_t base, ppc_insn* out, size_t nOut);

}  // namespace rex::codegen::ppc
