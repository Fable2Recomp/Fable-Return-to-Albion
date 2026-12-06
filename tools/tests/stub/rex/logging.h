// Test-only stand-in for rexglue's logging, for rule tests that compile a runtime source on its own.
#pragma once
#include <cstdio>
#define REXLOG_WARN(...) std::puts("REXLOG_WARN")
