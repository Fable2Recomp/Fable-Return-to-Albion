# PowerPC instruction decoder used by rexcodegen.
# The target keeps the name the SDK links, installs and exports.
add_library(disasm STATIC ppc_decoder.cpp)
target_include_directories(disasm PUBLIC $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}>)
target_compile_features(disasm PUBLIC cxx_std_20)
