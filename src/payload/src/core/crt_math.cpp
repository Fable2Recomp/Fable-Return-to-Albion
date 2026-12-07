// refii — guest CRT double math answered directly by the host's libm.
// PowerPC ABI: double arguments in f1, f2; result in f1.

#include <cmath>

#include <rex/ppc.h>

#define REFII_CRT_MATH_1(name, fn) \
  REX_EXTERN(name) { ctx.f1.f64 = fn(ctx.f1.f64); }

#define REFII_CRT_MATH_2(name, fn) \
  REX_EXTERN(name) { ctx.f1.f64 = fn(ctx.f1.f64, ctx.f2.f64); }

REFII_CRT_MATH_2(rex_pow, std::pow)
REFII_CRT_MATH_2(rex_atan2, std::atan2)
REFII_CRT_MATH_2(rex_fmod, std::fmod)
REFII_CRT_MATH_1(rex_sin, std::sin)
REFII_CRT_MATH_1(rex_cos, std::cos)
REFII_CRT_MATH_1(rex_tan, std::tan)
REFII_CRT_MATH_1(rex_exp, std::exp)
REFII_CRT_MATH_1(rex_log, std::log)
REFII_CRT_MATH_1(rex_asin, std::asin)
REFII_CRT_MATH_1(rex_acos, std::acos)
REFII_CRT_MATH_1(rex_atan, std::atan)
REFII_CRT_MATH_1(rex_floor, std::floor)
REFII_CRT_MATH_1(rex_ceil, std::ceil)

#undef REFII_CRT_MATH_1
#undef REFII_CRT_MATH_2
