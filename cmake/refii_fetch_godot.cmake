# Bundles the Godot editor that takes the release export, and the export template it fuses
# with the PCK. Pinned and hash-verified, exactly as refii_fetch_zig.cmake does for Zig.
#
# THE EXPORT NEEDS AN EDITOR, not a runtime. Godot's export logic lives in the editor build,
# and 4.7.1's SConstruct offers exactly three targets -- editor, template_release,
# template_debug -- so there is no headless or server-only editor to prefer. `--headless`,
# which refii_godot_export.cmake already passes, is a RUNTIME FLAG on the ordinary editor
# binary. That is why this fetches the editor rather than something smaller: nothing smaller
# exists.
#
# FETCHED RATHER THAN COMMITTED, and the pin is the part that lives in git. The editor
# executable is 179 MB and windows_release_x86_64.exe is 104 MB; GitHub rejects any file over
# 100 MB, so committing the official builds is not a thing the remote will accept, and Git LFS
# would put ~900 MB against a 1 GB free quota. The version and the SHA-256 below are the
# dependency as far as this repository is concerned -- they are tracked, they are reviewed
# with everything else, and a build without the artefact fails loudly naming what it wanted.
# That is the opposite of Godot/export_presets.cfg, which was .gitignored and so went missing
# on a second machine with nothing recorded to say it was ever needed.
#
# NOT BUILT FROM SOURCE, deliberately. It is buildable -- but the .NET editor is a three-stage
# build (compile with module_mono_enabled=yes, run it to --generate-mono-glue, then
# build_assemblies.py) before templates are even started, and it would add SCons and a second
# Python build path to a tree that already carries CMake, Ninja, vcpkg and Zig.
#
# ONLY THE TEMPLATE THIS TREE EXPORTS is staged. The .tpz carries every platform Godot ships,
# 1.2 GB unpacked, and a build tree exports one platform and one architecture -- the natives
# are per-arch and cannot be cross-staged (see refii_godot_export.cmake). Taking one template
# out of the archive keeps tools/godot at roughly a tenth of it.
#
# Cached, so repeat packaging is offline.

cmake_minimum_required(VERSION 3.24)

set(REFII_GODOT_VERSION "4.7.1-stable")

# The .NET build, because Godot/refii-launcher.csproj is C# against Godot.NET.Sdk/4.7.1 and
# project.godot lists "C#" in its features. The non-.NET editor cannot export this project.
set(REFII_GODOT_FLAVOUR "mono")

# The directory name Godot looks for templates under, from the .tpz's own version.txt rather
# than assembled from the version string. It is NOT derivable by concatenation -- the flavour
# suffix and the release status are both in it -- and getting it wrong produces "no export
# template found" at the end of a long build instead of at configure time.
set(REFII_GODOT_TEMPLATE_DIR "4.7.1.stable.mono")

set(_REFII_GODOT_BASE_URL
    "https://github.com/godotengine/godot/releases/download/${REFII_GODOT_VERSION}")

# The editor archive for the HOST that runs the export, and its SHA-256.
#
# Only the hosts we actually package from are pinned. An unpinned host is a hard error naming
# REFII_GODOT_EXECUTABLE, because silently falling back to whatever Godot is on PATH is how a
# release gets exported by an editor nobody chose.
# Godot does NOT name these by one pattern: the x86_64 Windows archive is "win64" while the
# ARM64 one is "windows_arm64", and Linux is "linux_<arch>" throughout. They are spelled out
# rather than assembled, so a wrong guess is impossible.
function(_refii_godot_editor_spec platform arch out_file out_sha)
    if(platform STREQUAL "windows" AND arch STREQUAL "x86_64")
        set(_f "Godot_v${REFII_GODOT_VERSION}_${REFII_GODOT_FLAVOUR}_win64.zip")
        set(_s "764a089809fb1a6f745686ce9f6d3ca83adce8fb60fb9a4e2324b63baaebaa45")
    elseif(platform STREQUAL "windows" AND arch STREQUAL "arm64")
        set(_f "Godot_v${REFII_GODOT_VERSION}_${REFII_GODOT_FLAVOUR}_windows_arm64.zip")
        set(_s "b6095e7866181157a32c5af12a6a5e516b26752ce344ae9da882c8eec49a3277")
    elseif(platform STREQUAL "linux" AND arch STREQUAL "x86_64")
        set(_f "Godot_v${REFII_GODOT_VERSION}_${REFII_GODOT_FLAVOUR}_linux_x86_64.zip")
        set(_s "6ca7ff0459f1b806900be683c1b0837c607a9c16834c530dc68c81b9fc3ae1f6")
    elseif(platform STREQUAL "linux" AND arch STREQUAL "arm64")
        set(_f "Godot_v${REFII_GODOT_VERSION}_${REFII_GODOT_FLAVOUR}_linux_arm64.zip")
        set(_s "8350cee2b8c4af1739eca3b31dc8885d86158d514de76c0152f03ffbd58e25ce")
    elseif(platform STREQUAL "macos" AND arch STREQUAL "arm64")
        # Godot ships the macOS editor universal only; it runs natively on Apple Silicon.
        set(_f "Godot_v${REFII_GODOT_VERSION}_${REFII_GODOT_FLAVOUR}_macos.universal.zip")
        set(_s "92cac516baa8ddc7756eeaa38a6d007778a968bfbf188db7c5d6e6ec21c5d52c")
    else()
        message(FATAL_ERROR
            "No pinned Godot editor for host ${platform}-${arch}. Add one to "
            "cmake/refii_fetch_godot.cmake, or set REFII_GODOT_EXECUTABLE to a "
            "Godot ${REFII_GODOT_VERSION} .NET binary you have already.")
    endif()

    set(${out_file} "${_f}" PARENT_SCOPE)
    set(${out_sha} "${_s}" PARENT_SCOPE)
endfunction()

# One archive carries every platform's templates, so it is pinned once.
function(_refii_godot_templates_spec out_file out_sha)
    set(${out_file}
        "Godot_v${REFII_GODOT_VERSION}_${REFII_GODOT_FLAVOUR}_export_templates.tpz"
        PARENT_SCOPE)
    set(${out_sha}
        "ef9a708be51ecd974cd7dccdcafd7a1870da3d3e1c24c072bdbb9818c7a7db63"
        PARENT_SCOPE)
endfunction()

# The name the export TARGET platform's release template has inside the .tpz. Windows and
# Linux disagree about the separator before the architecture, which is why this is a table
# and not a format string.
function(_refii_godot_template_name platform arch out_name)
    if(platform STREQUAL "windows")
        set(_n "windows_release_${arch}.exe")
    elseif(platform STREQUAL "linux")
        set(_n "linux_release.${arch}")
    elseif(platform STREQUAL "macos")
        # One zip holding macos_template.app, both configurations, universal binaries only.
        set(_n "macos.zip")
    else()
        message(FATAL_ERROR "No export template mapping for ${platform}-${arch}")
    endif()
    set(${out_name} "${_n}" PARENT_SCOPE)
endfunction()

# Where the executable lands inside <dest>. Separate because the already-staged check needs it
# before anything has been extracted.
function(_refii_godot_binary_path platform arch dest out_binary)
    if(platform STREQUAL "windows")
        # THE CONSOLE BUILD. The plain .exe is a GUI-subsystem binary: run headless from a
        # build it still detaches from the console, so --export-release prints nothing and a
        # failed export is indistinguishable from a slow one. The console wrapper writes to
        # the terminal it was started from, which is what makes a packaging failure readable
        # in the build log. It is a wrapper -- it needs the GUI executable beside it, which
        # staging the whole tree already guarantees.
        # Same naming split as the archives: "win64" on x86_64, "windows_arm64" on ARM64.
        if(arch STREQUAL "arm64")
            file(GLOB _candidates "${dest}/Godot_v*_windows_arm64_console.exe")
        else()
            file(GLOB _candidates "${dest}/Godot_v*_win64_console.exe")
        endif()
    elseif(platform STREQUAL "macos")
        # The archive root is the bundle itself, not a Godot_v* folder.
        file(GLOB _candidates "${dest}/Godot_mono.app/Contents/MacOS/Godot")
    else()
        # Linux is uniform: Godot_v<ver>_mono_linux.<arch>, and there is no console variant.
        file(GLOB _candidates "${dest}/Godot_v*_linux.${arch}")
    endif()

    # list(GET) is a hard error on an empty list, so the not-staged fallback has to be the
    # default rather than a correction after the fact -- the caller relies on this returning
    # a path that simply does not exist when nothing has been staged yet.
    set(_binary "${dest}/godot-not-staged")
    if(_candidates)
        list(GET _candidates 0 _binary)
    endif()
    set(${out_binary} "${_binary}" PARENT_SCOPE)
endfunction()

# THE macOS TEMPLATE IS UNIVERSAL ONLY. macos.zip carries godot_macos_{release,debug}.universal,
# and the exporter takes "godot_macos_<config>.<binary_format/architecture>"
# (platform/macos/export/export_plugin.cpp:1670 @ 4.7.1-stable), so an arm64 preset finds nothing
# and fails with "Requested template binary ... not found". Each binary is thinned to <arch> and
# the zip rebuilt in place. lipo and ditto are Apple tools, so this runs on an Apple host only --
# and the natives a macOS package carries are built on one anyway.
function(_refii_godot_thin_macos_template zip arch work)
    find_program(_lipo NAMES lipo)
    find_program(_ditto NAMES ditto)
    find_program(_zip NAMES zip)
    if(NOT _lipo OR NOT _ditto OR NOT _zip)
        message(FATAL_ERROR
            "Thinning the macOS export template needs lipo, ditto and zip (Xcode command line "
            "tools); a macOS package is made on a macOS host.")
    endif()

    file(REMOVE_RECURSE "${work}")
    file(MAKE_DIRECTORY "${work}")
    execute_process(COMMAND "${_ditto}" -x -k "${zip}" "${work}" RESULT_VARIABLE _rc)
    if(NOT _rc EQUAL 0)
        message(FATAL_ERROR "Could not unpack ${zip} (ditto exit ${_rc})")
    endif()

    set(_macos "${work}/macos_template.app/Contents/MacOS")
    if(NOT EXISTS "${_macos}/godot_macos_release.universal")
        message(FATAL_ERROR
            "${zip} has no macos_template.app/Contents/MacOS/godot_macos_release.universal; "
            "the macOS template layout has changed.")
    endif()
    foreach(_config release debug)
        set(_universal "${_macos}/godot_macos_${_config}.universal")
        if(NOT EXISTS "${_universal}")
            continue()
        endif()
        execute_process(
            COMMAND "${_lipo}" -thin "${arch}" "${_universal}"
                    -output "${_macos}/godot_macos_${_config}.${arch}"
            RESULT_VARIABLE _rc)
        if(NOT _rc EQUAL 0)
            message(FATAL_ERROR "lipo -thin ${arch} failed on ${_universal} (exit ${_rc})")
        endif()
        file(REMOVE "${_universal}")
    endforeach()

    # FILE ENTRIES ONLY (-D), symlinks kept as links (-y), no extra attributes (-X). The exporter
    # writes every entry under macos_template.app/ into the bundle as a file
    # (export_plugin.cpp:2020-2045), so a directory entry would fail the export and an AppleDouble
    # ._* entry would land in the bundle -- which is why this is zip and not ditto -c.
    file(REMOVE "${zip}")
    execute_process(
        COMMAND "${_zip}" -q -r -D -X -y "${zip}" macos_template.app
        WORKING_DIRECTORY "${work}"
        RESULT_VARIABLE _rc)
    if(NOT _rc EQUAL 0)
        message(FATAL_ERROR "Could not rebuild ${zip} (zip exit ${_rc})")
    endif()
    file(REMOVE_RECURSE "${work}")
endfunction()

# Downloads <file> into <cache_dir> unless a copy with the right hash is already there.
function(_refii_godot_download file sha cache_dir out_path)
    file(MAKE_DIRECTORY "${cache_dir}")
    set(_archive "${cache_dir}/${file}")

    if(EXISTS "${_archive}")
        file(SHA256 "${_archive}" _have)
        if(NOT _have STREQUAL sha)
            message(STATUS "Cached ${file} has the wrong hash; refetching")
            file(REMOVE "${_archive}")
        endif()
    endif()

    if(NOT EXISTS "${_archive}")
        message(STATUS "Downloading ${file}")
        file(DOWNLOAD
             "${_REFII_GODOT_BASE_URL}/${file}"
             "${_archive}"
             EXPECTED_HASH SHA256=${sha}
             SHOW_PROGRESS
             STATUS _status)
        list(GET _status 0 _code)
        if(NOT _code EQUAL 0)
            list(GET _status 1 _reason)
            file(REMOVE "${_archive}")
            message(FATAL_ERROR "Could not download ${file}: ${_reason}")
        endif()
    endif()

    set(${out_path} "${_archive}" PARENT_SCOPE)
endfunction()

# Stages the editor for <host_platform>-<host_arch> into <dest>, together with the release
# template for <target_platform>-<target_arch>, and reports the binary through <out_binary>.
function(refii_fetch_godot host_platform host_arch
                           target_platform target_arch
                           dest cache_dir out_binary)
    _refii_godot_editor_spec("${host_platform}" "${host_arch}" _editor_file _editor_sha)
    _refii_godot_templates_spec(_templates_file _templates_sha)
    _refii_godot_template_name("${target_platform}" "${target_arch}" _template_name)

    # The editor is staged whole and the template is added beside it, so the two steps are
    # not independent: re-extracting the editor would delete a template already placed. The
    # stamp records both pins, so a change to either re-does the whole thing.
    set(_stamp "${dest}/.refii-godot-stamp")
    set(_want "${REFII_GODOT_VERSION} ${_editor_sha} ${_templates_sha} ${_template_name}")
    if(target_platform STREQUAL "macos")
        string(APPEND _want " thin-${target_arch}")
    endif()
    if(EXISTS "${_stamp}")
        file(READ "${_stamp}" _have)
        string(STRIP "${_have}" _have)
        if(_have STREQUAL _want)
            _refii_godot_binary_path("${host_platform}" "${host_arch}" "${dest}" _binary)
            if(EXISTS "${_binary}")
                set(${out_binary} "${_binary}" PARENT_SCOPE)
                return()
            endif()
        endif()
    endif()

    _refii_godot_download("${_editor_file}" "${_editor_sha}" "${cache_dir}" _editor_archive)
    _refii_godot_download("${_templates_file}" "${_templates_sha}" "${cache_dir}"
                          _templates_archive)

    set(_work "${cache_dir}/extract-godot-${host_platform}-${host_arch}")
    file(REMOVE_RECURSE "${_work}")
    file(MAKE_DIRECTORY "${_work}")
    # THE WHOLE TREE, not just the executable. GodotSharp/ beside it carries the .NET API
    # assemblies the editor loads to build the C# project; an editor without it cannot open
    # a C# project at all, let alone export one.
    file(REMOVE_RECURSE "${dest}")
    file(MAKE_DIRECTORY "${dest}")
    if(host_platform STREQUAL "macos")
        # The archive root is Godot_mono.app, staged whole (GodotSharp/ is in its
        # Contents/Resources). ditto keeps the modes and the bundle's own signature intact.
        execute_process(COMMAND ditto -x -k "${_editor_archive}" "${_work}" RESULT_VARIABLE _rc)
        if(NOT _rc EQUAL 0 OR NOT IS_DIRECTORY "${_work}/Godot_mono.app")
            message(FATAL_ERROR "Unexpected layout inside ${_editor_file}")
        endif()
        execute_process(COMMAND ditto "${_work}/Godot_mono.app" "${dest}/Godot_mono.app"
                        RESULT_VARIABLE _rc)
        if(NOT _rc EQUAL 0)
            message(FATAL_ERROR "Could not stage Godot_mono.app into ${dest} (ditto exit ${_rc})")
        endif()
    else()
        file(ARCHIVE_EXTRACT INPUT "${_editor_archive}" DESTINATION "${_work}")

        file(GLOB _root "${_work}/Godot_v*")
        if(NOT _root)
            message(FATAL_ERROR "Unexpected layout inside ${_editor_file}")
        endif()

        file(COPY "${_root}/" DESTINATION "${dest}")
    endif()

    _refii_godot_binary_path("${host_platform}" "${host_arch}" "${dest}" _binary)
    if(NOT EXISTS "${_binary}")
        message(FATAL_ERROR "Godot staged but ${_binary} is missing")
    endif()
    file(CHMOD "${_binary}"
         PERMISSIONS OWNER_READ OWNER_WRITE OWNER_EXECUTE
                     GROUP_READ GROUP_EXECUTE WORLD_READ WORLD_EXECUTE)

    # SELF-CONTAINED MODE. `._sc_` beside the executable makes Godot put its data directory
    # at <exe dir>/editor_data instead of %APPDATA%\Godot or ~/.local/share/godot
    # (editor/file_system/editor_paths.cpp:137). On macOS Godot looks for it beside the .app,
    # not in Contents/MacOS (editor_paths.cpp:145-157), so this one file serves both layouts and
    # editor_data/ lands beside Godot_mono.app. Without it the templates would have to be
    # installed into the machine's Godot profile, where they are invisible to this repository,
    # collide with any other Godot the developer has, and make the packaged output depend on
    # which machine ran it.
    file(WRITE "${dest}/._sc_" "")

    set(_template_dir "${dest}/editor_data/export_templates/${REFII_GODOT_TEMPLATE_DIR}")
    file(MAKE_DIRECTORY "${_template_dir}")

    set(_template_work "${cache_dir}/extract-godot-templates")
    file(REMOVE_RECURSE "${_template_work}")
    file(MAKE_DIRECTORY "${_template_work}")

    # The .tpz is a zip whatever the extension says, and CMake unpacks it by content. Its
    # entries all sit under templates/.
    file(ARCHIVE_EXTRACT INPUT "${_templates_archive}" DESTINATION "${_template_work}"
         PATTERNS "templates/${_template_name}" "templates/version.txt")

    if(NOT EXISTS "${_template_work}/templates/${_template_name}")
        message(FATAL_ERROR
            "${_templates_file} has no ${_template_name}; the export template naming for "
            "${target_platform}-${target_arch} has changed.")
    endif()

    file(COPY "${_template_work}/templates/${_template_name}"
         DESTINATION "${_template_dir}")
    file(COPY "${_template_work}/templates/version.txt" DESTINATION "${_template_dir}")
    file(CHMOD "${_template_dir}/${_template_name}"
         PERMISSIONS OWNER_READ OWNER_WRITE OWNER_EXECUTE
                     GROUP_READ GROUP_EXECUTE WORLD_READ WORLD_EXECUTE)

    if(target_platform STREQUAL "macos")
        _refii_godot_thin_macos_template("${_template_dir}/${_template_name}" "${target_arch}"
                                         "${cache_dir}/thin-macos-template")
    endif()

    file(REMOVE_RECURSE "${_work}" "${_template_work}")
    file(WRITE "${_stamp}" "${_want}\n")

    message(STATUS
        "Bundled Godot ${REFII_GODOT_VERSION} (${REFII_GODOT_FLAVOUR}) for "
        "${host_platform}-${host_arch}, with the ${target_platform}-${target_arch} "
        "release template")
    set(${out_binary} "${_binary}" PARENT_SCOPE)
endfunction()
