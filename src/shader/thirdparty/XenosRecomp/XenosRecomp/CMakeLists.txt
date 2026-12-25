project(XenosRecomp)

# The directory mode of the original program: a folder of shaders compiled into one SPIR-V and
# DXIL cache. The only thing here that calls dxcompiler, so without it the library does not link it.
option(XENOS_RECOMP_SHADER_CACHE "Build the shader cache mode, which links dxcompiler" ON)

if (WIN32 AND XENOS_RECOMP_SHADER_CACHE)
    option(XENOS_RECOMP_DXIL "Generate DXIL shader cache" ON)
endif()

set(SMOLV_SOURCE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../thirdparty/smol-v/source")

add_library(XenosRecomp SHARED 
    constant_table.h
    main.cpp
    pch.h
    shader.h
    shader_code.h
    shader_recompiler.cpp
    shader_recompiler.h)

if (XENOS_RECOMP_SHADER_CACHE)
    target_sources(XenosRecomp PRIVATE
        dxc_compiler.cpp
        dxc_compiler.h
        "${SMOLV_SOURCE_DIR}/smolv.cpp")
    target_compile_definitions(XenosRecomp PRIVATE XENOS_RECOMP_SHADER_CACHE)
    target_link_libraries(XenosRecomp PRIVATE Microsoft::DirectXShaderCompiler)
endif()

target_link_libraries(XenosRecomp PRIVATE
    xxHash::xxhash
    libzstd_static
    fmt::fmt)

target_include_directories(XenosRecomp
    PUBLIC
        ${CMAKE_CURRENT_SOURCE_DIR}
    PRIVATE
        ${SMOLV_SOURCE_DIR}
)

target_precompile_headers(XenosRecomp PRIVATE pch.h)

set_target_properties(XenosRecomp PROPERTIES
    OUTPUT_NAME XenosRecomp
    POSITION_INDEPENDENT_CODE ON
    BUILD_RPATH "$ORIGIN"
    INSTALL_RPATH "$ORIGIN"
)

if (CMAKE_CXX_COMPILER_ID STREQUAL "Clang" OR CMAKE_CXX_COMPILER_ID STREQUAL "AppleClang")
    target_compile_options(XenosRecomp PRIVATE -Wno-switch -Wno-unused-variable -Wno-null-arithmetic -fms-extensions)

    include(CheckCXXSymbolExists)
    check_cxx_symbol_exists(_LIBCPP_VERSION version LIBCPP)
    if(LIBCPP)
        # Allows using std::execution
        target_compile_options(XenosRecomp PRIVATE -fexperimental-library)
    endif()
endif()

if (WIN32)
    set_target_properties(XenosRecomp PROPERTIES WINDOWS_EXPORT_ALL_SYMBOLS ON)
    target_compile_definitions(XenosRecomp PRIVATE _CRT_SECURE_NO_WARNINGS)
    target_compile_definitions(XenosRecomp PRIVATE XENOSRECOMP_API_EXPORT)
    # Empty without the shader cache mode, and copying nothing is an error.
    if (XENOS_RECOMP_SHADER_CACHE)
        add_custom_command(TARGET XenosRecomp POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E copy_if_different
                $<TARGET_RUNTIME_DLLS:XenosRecomp>
                $<TARGET_FILE_DIR:XenosRecomp>
            COMMAND_EXPAND_LISTS
        )
    endif()
endif()

if (XENOS_RECOMP_SHADER_CACHE AND XENOS_RECOMP_DXIL)
    target_compile_definitions(XenosRecomp PRIVATE XENOS_RECOMP_DXIL)
    target_link_libraries(XenosRecomp PRIVATE Microsoft::DXIL)
endif()
