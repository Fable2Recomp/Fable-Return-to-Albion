// refii-lua32: runs one Lua text from standard input, for the tests.
//
//   refii-lua32 [<chunkname>] < in.lua
//
// The interpreter is the game's: the vendored Lua 5.1.2 with `continue` and 4-byte float
// numbers (luac32_luaconf.h), compiled as C++ inside a namespace as luadec_oracle.cpp
// compiles it, with the base, string, table and math libraries.
// Exit codes: 0 ran, 1 the script raised an error (on standard error), 2 it does not compile.
#include <assert.h>
#include <ctype.h>
#include <errno.h>
#include <limits.h>
#include <locale.h>
#include <math.h>
#include <setjmp.h>
#include <stdarg.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#include <iostream>
#include <iterator>
#include <string>

#include "luac32_luaconf.h"

#define LUA_CORE
// clang's <stddef.h> re-emits `namespace std { nullptr_t }` inside the namespace under
// _MSC_EXTENSIONS (see luadec_oracle.cpp).
#pragma push_macro("_MSC_EXTENSIONS")
#undef _MSC_EXTENSIONS
namespace refii::lua32 {
#include "lapi.c"
#include "lcode.c"
#include "ldebug.c"
#include "ldo.c"
#include "ldump.c"
#include "lfunc.c"
#include "lgc.c"
#include "llex.c"
#include "lmem.c"
#include "lobject.c"
#include "lopcodes.c"
#include "lparser.c"
#include "lstate.c"
#include "lstring.c"
#include "ltable.c"
#include "ltm.c"
#include "lundump.c"
#include "lvm.c"
#include "lzio.c"
#include "lauxlib.c"
#include "lbaselib.c"
#include "lmathlib.c"
#include "lstrlib.c"
#include "ltablib.c"
}  // namespace refii::lua32
#pragma pop_macro("_MSC_EXTENSIONS")

int main(int argc, char** argv) {
    using namespace refii::lua32;

    const std::string text{std::istreambuf_iterator<char>(std::cin), std::istreambuf_iterator<char>()};
    lua_State* L = luaL_newstate();
    for (const lua_CFunction open : {luaopen_base, luaopen_string, luaopen_table, luaopen_math}) {
        lua_pushcfunction(L, open);
        lua_call(L, 0, 0);
    }

    int result = 0;
    if (luaL_loadbuffer(L, text.data(), text.size(), argc > 1 ? argv[1] : "=stdin") != 0) {
        result = 2;
    } else if (lua_pcall(L, 0, 0, 0) != 0) {
        result = 1;
    }
    if (result != 0) {
        const char* message = lua_tostring(L, -1);
        fprintf(stderr, "%s\n", message != nullptr ? message : "(the error is not a string)");
    }
    lua_close(L);
    return result;
}
