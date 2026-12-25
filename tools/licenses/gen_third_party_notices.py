#!/usr/bin/env python3
"""Writes THIRD_PARTY_NOTICES.txt: the licence of every third-party component a release ships.

Run it again whenever a submodule, a rexnet crate, the Godot pin, the .NET runtime, the Rust
toolchain or the Android dependencies change:

    python3 tools/licenses/gen_third_party_notices.py --android-godot PATH [--godot PATH]

Licence texts are copied from the files that ship with each component, never retyped. The few
texts that are not in the tree were fetched from upstream, at the version that ships, into
tools/licenses/texts/. Identical texts are printed once, under the list of components that use them.

Inputs it needs on the machine: the submodules, cargo (for the rexnet dependency graph, read
--offline), the pinned Godot editor and the official 4.7.1 .NET editor the Android package is
exported with (each prints its own licence data).
"""

import argparse
import glob
import html
import json
import os
import re
import subprocess
import sys
import tempfile
import textwrap
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TEXTS = ROOT / "tools/licenses/texts"
RX = "rexglue-net/rexglue-sdk/thirdparty"
OUT = ROOT / "THIRD_PARTY_NOTICES.txt"
SCRATCH = Path(os.environ.get("TMPDIR") or Path.home() / ".cache/refii-scratch/notices")

# The platforms a release is built for; crates needed only elsewhere (UEFI, wasm) are not in any
# shipped binary.
RELEASE_TARGETS = ["x86_64-unknown-linux-gnu", "aarch64-unknown-linux-gnu",
                   "x86_64-pc-windows-msvc", "aarch64-pc-windows-msvc",
                   "aarch64-apple-darwin", "aarch64-linux-android"]

# The runtimes the exports ship, not the SDK that builds them: the texts in texts/ come from the
# microsoft.netcore.app.runtime.* packages of these versions.
DOTNET_VERSIONS = [("10.0.16", "desktop", "dotnet-10.0-ThirdPartyNotices.txt"),
                   ("9.0.23", "Android", "dotnet-9.0-ThirdPartyNotices.txt")]

ZSTD = "src/shader/thirdparty/XenosRecomp/thirdparty/zstd"
SHADOW = "rexglue-net/shadow/rexglue-sdk"

# A file reference is a path, or (path, first_line, last_line) for a licence carried in a
# source file's header comment. pin names a submodule of rexglue-sdk whose commit is printed.
NATIVE = [
    # --- rexglue: runtime, kernel and the code generator -------------------------------------
    dict(name="rexglue-sdk (includes code from Xenia)", url="https://github.com/Loreaxe/rexglue-sdk",
         spdx="BSD-3-Clause", files=["rexglue-net/rexglue-sdk/LICENSE"]),
    # Its code is in the SDK's PPC headers (context.h, intrinsics.h, func.h), fpscr.h and parts of src/codegen.
    dict(name="XenonRecomp (parts of rexglue's code generator and PowerPC headers)",
         url="https://github.com/hedge-dev/XenonRecomp", spdx="MIT", files=["tools/licenses/texts/XenonRecomp-LICENSE.md"]),
    dict(name="PowerPC decoder of the code generator (Return to Albion; base opcodes from Xenia's tables)",
         spdx="BSD-3-Clause", files=[f"{SHADOW}/src/codegen/ppc_decoder/LICENSE"]),
    dict(name="VIXL (AArch64 load/store decoding in the rexglue runtime)", url="https://github.com/Linaro/vixl",
         spdx="BSD-3-Clause", files=[("rexglue-net/rexglue-sdk/src/core/exception_handler.cpp", 19, 43)]),
    dict(name="freedreno (Xenos instruction definitions in the rexglue runtime)",
         url="https://github.com/freedreno/freedreno", spdx="MIT",
         files=[("rexglue-net/rexglue-sdk/include/rex/graphics/format/ucode.h", 61, 83)]),
    # Only the two API headers: no DirectX compiler library or tool is shipped.
    dict(name="DirectX Shader Compiler API headers (dxcapi.h, DxbcConverter.h; in the rexglue runtime and "
              "bin/recompile/include, Windows only)", url="https://github.com/microsoft/DirectXShaderCompiler", spdx="NCSA",
         files=[(f"{RX}/dxc/include/dxcapi.h", 2, 11), ("tools/licenses/texts/DirectXShaderCompiler-LICENSE.TXT", 1, 43)]),
    dict(name="DirectXTex (float conversions in the rexglue runtime)", url="https://github.com/microsoft/DirectXTex",
         spdx="MIT", files=["tools/licenses/texts/DirectXTex-LICENSE.txt"]),
    dict(name="Boost.Context 1.89.0 (rexglue runtime, Android only)", url="https://github.com/boostorg/context",
         spdx="BSL-1.0", files=[(f"{SHADOW}/thirdparty/boost_context_android/make_arm64_aapcs_elf_gas.S", 1, 6),
                               f"{SHADOW}/thirdparty/boost_context_android/LICENSE_1_0.txt"]),
    dict(name="FFmpeg 4.4 (libavcodec, libavutil)", url="https://github.com/wmarti/FFmpeg", pin="thirdparty/FFmpeg",
         spdx="LGPL-2.1-or-later", files=[f"{RX}/FFmpeg/LICENSE.md", f"{RX}/FFmpeg/COPYING.LGPLv2.1"]),
    dict(name="Independent JPEG Group DCT (in FFmpeg)", url="https://www.ijg.org", spdx="IJG",
         files=[(f"{RX}/FFmpeg/libavcodec/jfdctfst.c", 1, 38), (f"{RX}/FFmpeg/libavcodec/jrevdct.c", 1, 38),
                (f"{RX}/FFmpeg/libavcodec/jfdctint_template.c", 1, 38)]),
    dict(name="MIPS Technologies fixed-point FFT (in FFmpeg)", spdx="BSD-3-Clause",
         files=[(f"{RX}/FFmpeg/libavcodec/fft_fixed_32.c", 1, 31)]),
    dict(name="Floating point AAN DCT (in FFmpeg)", spdx="ISC", files=[(f"{RX}/FFmpeg/libavcodec/faandct.c", 1, 19)]),
    dict(name="musl scanf (in FFmpeg)", url="https://musl.libc.org", spdx="MIT",
         files=[(f"{RX}/FFmpeg/libavutil/avsscanf.c", 1, 22)]),
    dict(name="Adler-32 from zlib (in FFmpeg)", spdx="Zlib", files=[(f"{RX}/FFmpeg/libavutil/adler32.c", 1, 22)]),
    dict(name="libmspack (LZX decoder)", url="https://github.com/kyz/libmspack", pin="thirdparty/libmspack",
         spdx="LGPL-2.1-only",
         files=[(f"{RX}/libmspack/libmspack/mspack/lzxd.c", 1, 11), f"{RX}/libmspack/libmspack/COPYING.LIB"]),
    dict(name="{fmt}", url="https://github.com/fmtlib/fmt", spdx="MIT", files=[f"{RX}/fmt/LICENSE"]),
    dict(name="spdlog", url="https://github.com/gabime/spdlog", spdx="MIT", files=[f"{RX}/spdlog/LICENSE"]),
    dict(name="Dear ImGui", url="https://github.com/ocornut/imgui", spdx="MIT", files=[f"{RX}/imgui/LICENSE.txt"]),
    dict(name="toml++", url="https://github.com/marzer/tomlplusplus", spdx="MIT", files=[f"{RX}/tomlplusplus/LICENSE"]),
    dict(name="inja", url="https://github.com/pantor/inja", spdx="MIT", files=[f"{RX}/inja/LICENSE"]),
    dict(name="JSON for Modern C++ (via inja; with MIT code by Bj\u00f6rn Hoehrmann, 2008-2009, Florian Loitsch, 2009, "
              "and The Abseil Authors, 2018)", url="https://github.com/nlohmann/json", spdx="MIT",
         files=["tools/licenses/texts/nlohmann-json-LICENSE.MIT"]),
    dict(name="CLI11", url="https://github.com/CLIUtils/CLI11", spdx="BSD-3-Clause", files=[f"{RX}/cli11/LICENSE"]),
    dict(name="UTF8-CPP", url="https://github.com/nemtrif/utfcpp", spdx="BSL-1.0", files=[f"{RX}/utfcpp/LICENSE"]),
    dict(name="o1heap", url="https://github.com/pavel-kirienko/o1heap", spdx="MIT", files=[f"{RX}/o1heap/LICENSE"]),
    dict(name="SIMDe", url="https://github.com/simd-everywhere/simde", spdx="MIT", files=[f"{RX}/simde/COPYING"]),
    dict(name="munit (test headers of SIMDe, in bin/recompile/include)", url="https://github.com/nemequ/munit",
         spdx="MIT", files=[(f"{RX}/simde/test/munit/munit.h", 1, 23)]),
    dict(name="xxHash", url="https://github.com/Cyan4973/xxHash", spdx="BSD-2-Clause", files=[f"{RX}/xxHash/LICENSE"]),
    dict(name="SDL 3", url="https://github.com/libsdl-org/SDL", spdx="Zlib", files=[f"{RX}/sdl3/LICENSE.txt"]),
    dict(name="Steam controller list (in SDL 3)", spdx="Zlib", files=[(f"{RX}/sdl3/src/joystick/controller_list.h", 1, 19)]),
    dict(name="HIDAPI (in SDL 3)", url="https://github.com/libusb/hidapi", spdx="BSD-3-Clause",
         files=[f"{RX}/sdl3/src/hidapi/LICENSE-bsd.txt"]),
    dict(name="yuv2rgb (in SDL 3)", url="https://github.com/descampsa/yuv2rgb", spdx="BSD-3-Clause",
         files=[f"{RX}/sdl3/src/video/yuv2rgb/LICENSE"]),
    dict(name="FDLIBM (in SDL 3)", spdx="see text", files=[(f"{RX}/sdl3/src/libm/e_atan2.c", 2, 11)]),
    dict(name="X11 keysym table (in SDL 3)", spdx="MIT", files=[(f"{RX}/sdl3/src/events/imKStoUCS.c", 1, 25)]),
    dict(name="EDID parser (in SDL 3)", spdx="MIT", files=[(f"{RX}/sdl3/src/video/x11/edid.h", 1, 23)]),
    dict(name="XSETTINGS client (in SDL 3)", spdx="HPND-sell-variant",
         files=[(f"{RX}/sdl3/src/video/x11/xsettings-client.c", 1, 23)]),
    dict(name="Wayland protocols (in SDL 3)", url="https://gitlab.freedesktop.org/wayland/wayland-protocols", spdx="MIT",
         wayland=f"{RX}/sdl3/wayland-protocols", files=[]),
    dict(name="Tracy Profiler", url="https://github.com/wolfpld/tracy", spdx="BSD-3-Clause", files=[f"{RX}/tracy/LICENSE"]),
    dict(name="LZ4 (in the Tracy library)", url="https://github.com/lz4/lz4", spdx="BSD-2-Clause",
         files=[(f"{RX}/tracy/public/common/tracy_lz4.cpp", 1, 34)]),
    dict(name="libbacktrace (in the Tracy library)", url="https://github.com/ianlancetaylor/libbacktrace",
         spdx="BSD-3-Clause", files=[(f"{RX}/tracy/public/libbacktrace/alloc.cpp", 1, 32)]),
    dict(name="concurrentqueue (in the Tracy library)", url="https://github.com/cameron314/concurrentqueue",
         spdx="BSD-2-Clause", files=[(f"{RX}/tracy/public/client/tracy_concurrentqueue.h", 7, 28)]),
    dict(name="SPSCQueue (in the Tracy library)", url="https://github.com/rigtorp/SPSCQueue", spdx="MIT",
         files=[(f"{RX}/tracy/public/client/tracy_SPSCQueue.h", 1, 21)]),
    dict(name="rpmalloc (in the Tracy library)", url="https://github.com/mjansson/rpmalloc", spdx="public domain",
         files=[(f"{RX}/tracy/public/client/tracy_rpmalloc.cpp", 3, 12)]),
    dict(name="robin-hood-hashing (in the Tracy library)", url="https://github.com/martinus/robin-hood-hashing",
         spdx="MIT", files=[(f"{RX}/tracy/server/tracy_robin_hood.h", 9, 32)]),
    dict(name="pdqsort (in the Tracy library)", url="https://github.com/orlp/pdqsort", spdx="Zlib",
         files=[(f"{RX}/tracy/server/tracy_pdqsort.h", 1, 20)]),
    # In the Tracy library: the in-game Worker disassembles the code a capture transfers.
    dict(name="Capstone (x86 and AArch64, in the Tracy library)", url="https://github.com/capstone-engine/capstone",
         spdx="BSD-3-Clause AND NCSA",
         files=["rexglue-net/shadow/rexglue-sdk/thirdparty/capstone/LICENSES/LICENSE.TXT",
                "rexglue-net/shadow/rexglue-sdk/thirdparty/capstone/LICENSES/LICENSE_LLVM.TXT"]),
    dict(name="disruptorplus", url="https://github.com/lewissbaker/disruptorplus", spdx="MIT",
         files=["tools/licenses/texts/disruptorplus-LICENSE.txt"]),
    dict(name="tiny-AES-c", url="https://github.com/kokke/tiny-AES-c", spdx="Unlicense",
         files=["tools/licenses/texts/tiny-AES-c-unlicense.txt"]),
    dict(name="aes_128", url="https://github.com/openluopworld/aes_128", spdx="MIT", files=[f"{RX}/aes_128/LICENSE"]),
    dict(name="DES implementation", spdx="see text", files=[f"{RX}/crypto/des/LICENSE"]),
    dict(name="RC4 implementation (Whistle Communications)", spdx="see text", files=[(f"{RX}/crypto/rc4.c", 1, 35)]),
    dict(name="Rijndael reference implementation", spdx="public domain",
         files=[(f"{RX}/crypto/rijndael-alg-fst.c", 1, 25)]),
    dict(name="SHA-256 (Stephan Brumme)", spdx="Zlib", files=[(f"{RX}/crypto/sha256.cpp", 1, 6)]),
    dict(name="TinySHA1", url="https://github.com/mohaps/TinySHA1", spdx="ISC",
         files=[(f"{RX}/crypto/TinySHA1.hpp", 1, 24)]),
    dict(name="stb_image", url="https://github.com/nothings/stb", spdx="MIT OR Unlicense",
         files=[(f"{RX}/stb/stb_image.h", 7946, 7984)]),
    dict(name="RenderDoc in-application API header", url="https://github.com/baldurk/renderdoc", spdx="MIT",
         files=[(f"{RX}/renderdoc/renderdoc_app.h", 1, 23)]),
    dict(name="DXBC checksum (AMD, derived from RSA MD5)", spdx="see text",
         files=[(f"{RX}/dxbc/DXBCChecksum.cpp", 1, 72)]),
    dict(name="Vulkan-Headers", url="https://github.com/KhronosGroup/Vulkan-Headers", spdx="Apache-2.0 OR MIT",
         files=[f"{RX}/vulkan-headers/LICENSE.md"]),
    dict(name="Vulkan Memory Allocator", url="https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator",
         spdx="MIT", files=[f"{RX}/vulkan-memory-allocator/LICENSE.txt"]),
    dict(name="SPIRV-Headers", url="https://github.com/KhronosGroup/SPIRV-Headers", spdx="MIT",
         files=[f"{RX}/spirv-headers/LICENSE"]),
    dict(name="SPIRV-Tools", url="https://github.com/KhronosGroup/SPIRV-Tools", spdx="Apache-2.0",
         files=[f"{RX}/spirv-tools/LICENSE"]),
    dict(name="glslang", url="https://github.com/KhronosGroup/glslang", spdx="BSD-3-Clause AND others, see text",
         files=[f"{RX}/glslang/LICENSE.txt"]),
    # --- refii ---------------------------------------------------------------------------------
    dict(name="Lua 5.1", url="https://www.lua.org", spdx="MIT", files=["Fable2/src/lua/thirdparty/lua512/COPYRIGHT"]),
    dict(name="zlib", url="https://github.com/madler/zlib", spdx="Zlib", files=["src/extractor/thirdparty/zlib/LICENSE"]),
    dict(name="XenosRecomp", url="https://github.com/hedge-dev/XenosRecomp", spdx="MIT",
         files=["src/shader/thirdparty/XenosRecomp/LICENSE.md"]),
    dict(name="{fmt} (via XenosRecomp)", url="https://github.com/fmtlib/fmt", spdx="MIT",
         files=["src/shader/thirdparty/XenosRecomp/thirdparty/fmt/LICENSE"]),
    dict(name="xxHash (via XenosRecomp)", url="https://github.com/Cyan4973/xxHash", spdx="BSD-2-Clause",
         files=["src/shader/thirdparty/XenosRecomp/thirdparty/xxHash/LICENSE"]),
    dict(name="Zstandard (via XenosRecomp; also in the Tracy library)", url="https://github.com/facebook/zstd", spdx="BSD-3-Clause",
         files=[f"{ZSTD}/LICENSE"]),
    dict(name="libdivsufsort-lite (in Zstandard)", url="https://github.com/y-256/libdivsufsort", spdx="MIT",
         files=[(f"{ZSTD}/lib/dictBuilder/divsufsort.c", 1, 25)]),
    dict(name="zstdmt threading wrapper (in Zstandard)", url="https://github.com/mcmilk/zstdmt", spdx="BSD-3-Clause",
         files=[(f"{ZSTD}/lib/common/threading.c", 1, 12), f"{ZSTD}/LICENSE"]),
    dict(name="extract-xiso (logic in Godot/src/xiso)", url="https://github.com/XboxDev/extract-xiso",
         spdx="BSD-4-Clause-style, see text", files=["Godot/src/xiso/extract-xiso-LICENSE.txt"]),
    dict(name="ncnn (texture upscaler, when built)", url="https://github.com/Tencent/ncnn", spdx="BSD-3-Clause",
         files=["src/thirdparty/ncnn/LICENSE.txt"]),
    # --- the bundled C++ toolchain ---------------------------------------------------------------
    dict(name="GNU libstdc++ headers (bin/recompile/stdcxx)", url="https://gcc.gnu.org/onlinedocs/libstdc++/",
         spdx="GPL-3.0-or-later WITH GCC-exception-3.1",
         files=["tools/licenses/texts/GCC-exception-3.1.txt", f"{RX}/FFmpeg/COPYING.GPLv3"]),
    dict(name="LLVM, Clang, LLD and libc++ (in the Zig toolchain in bin/recompile/zig; on Android librefii_clang.so, "
              "librefii_lld.so and libc++_shared.so)", url="https://github.com/llvm/llvm-project",
         spdx="Apache-2.0 WITH LLVM-exception", files=["tools/licenses/texts/LLVM-LICENSE.TXT"]),
    # --- the macOS export template -----------------------------------------------------------------
    # Linked into Godot's official macOS binary, but not in the licence data the engine reports.
    dict(name="MoltenVK (in the Godot binary, macOS only)", url="https://github.com/KhronosGroup/MoltenVK",
         spdx="Apache-2.0", files=[f"{RX}/moltenvk/LICENSE"]),
    dict(name="cereal (in MoltenVK, macOS only)", url="https://github.com/USCiLab/cereal", spdx="BSD-3-Clause",
         files=["tools/licenses/texts/cereal-LICENSE.txt"]),
    # --- media in the launcher's data -------------------------------------------------------------
    dict(name="EB Garamond Medium 1.002 (the launcher's font, Godot/assets/launcher/EBGaramond-Medium.ttf)",
         url="https://github.com/octaviopardo/EBGaramond12", spdx="OFL-1.1",
         files=["Godot/assets/launcher/EBGaramond-OFL.txt"]),
    # The files' own tags say "CC0 / WTFPL / Public domain".
    dict(name="Thunder sounds #3113 and #3114 by Joseph Sardin, BigSoundBank (Godot/assets/dynamic_sky/thunder-*.mp3)",
         url="https://bigsoundbank.com", spdx="CC0-1.0", files=["tools/licenses/texts/CC0-1.0.txt"]),
    dict(name="CGI Moon Kit, LRO WAC colour map (Godot/assets/dynamic_sky/lroc_color_2k.jpg)",
         url="https://svs.gsfc.nasa.gov/4720", spdx="public domain", text="Image: NASA's Scientific Visualization Studio."),
    dict(name="Deep Star Maps 2020 (Godot/assets/dynamic_sky/starmap_2020_4k.exr)",
         url="https://svs.gsfc.nasa.gov/4851", spdx="public domain", text="Image: NASA's Scientific Visualization Studio."),
]

# The Java and Kotlin libraries in the Android package (its classes.dex), from Godot's Gradle build.
# Every one declares the Apache License 2.0 in its Maven metadata.
ANDROID_LIBRARIES = """\
androidx.activity:activity 1.8.1
androidx.annotation:annotation 1.8.1
androidx.arch.core:core-common, core-runtime 2.2.0
androidx.collection:collection 1.1.0
androidx.concurrent:concurrent-futures 1.1.0
androidx.core:core 1.8.0
androidx.core:core-splashscreen 1.0.1
androidx.customview:customview 1.0.0
androidx.documentfile:documentfile 1.1.0
androidx.fragment:fragment 1.8.6
androidx.lifecycle:lifecycle-* 2.6.1
androidx.loader:loader 1.0.0
androidx.profileinstaller:profileinstaller 1.3.1
androidx.savedstate:savedstate 1.2.1
androidx.startup:startup-runtime 1.1.1
androidx.tracing:tracing 1.0.0
androidx.versionedparcelable:versionedparcelable 1.1.1
androidx.viewpager:viewpager 1.0.0
com.google.guava:listenablefuture 1.0
org.jetbrains:annotations
org.jetbrains.kotlin:kotlin-stdlib 2.1.21
org.jetbrains.kotlinx:kotlinx-coroutines-core, kotlinx-coroutines-android"""

PREAMBLE = """\
THIRD-PARTY NOTICES
===================

Fable 2: Return to Albion is licensed under the MIT licence in LICENSE. A release also contains
the third-party software listed below, each under its own licence. The full text of every licence
follows its list of components; components that share an identical text are listed together.

Generated by tools/licenses/gen_third_party_notices.py. Do not edit by hand.


TERMS THAT GO BEYOND KEEPING A NOTICE
-------------------------------------

* The disc image reader is a derivative of extract-xiso. Its licence requires this acknowledgement:
  This product includes software developed by in <in@fishtank.com>.

* FFmpeg (in the binkdecode and xmadecode libraries and the rexglue runtime) and libmspack (in
  the rexglue runtime) are licensed under the GNU Lesser General Public License, version 2.1;
  FFmpeg also under any later version. Its full text is below. Their source, at the commits listed
  below, is at the URLs given there, in the Fable 2: Return to Albion source of the same version,
  and in the lgpl-source-ffmpeg-libmspack archive attached to each release. You may modify
  those libraries, rebuild the files that contain them and use the result in place of the ones
  supplied.

* This software is based in part on the work of the Independent JPEG Group.

* The GNU libstdc++ headers in bin/recompile/stdcxx are licensed under the GPL, version 3, with
  the GCC Runtime Library Exception, version 3.1. They are used to compile the game code on your
  machine; the exception lets the result be distributed under any terms.

* The Zig toolchain in bin/recompile/zig ships with its own LICENSE file and the licence files of
  the libraries it bundles, in that directory.

* On Windows the release includes the Microsoft Visual C++ runtime, redistributed under the
  Microsoft Visual Studio redistributable terms.

* The Android package has no bin/ directory: its compiler is librefii_clang.so and librefii_lld.so,
  and the licences of the headers it uses are in licenses/ inside assets/phonecompiler/data.zip.

Fable 2: Return to Albion is not affiliated with or endorsed by Microsoft or its studios.

Fable 2: Return to Albion contains no code or data from Fable 2. The game code built on your machine and every game
asset belong to their owners.


CONTENTS
--------

  1. Native libraries, tools and media
  2. Rust crates (rexnet networking) and the Rust standard library
  3. Godot Engine
  4. .NET runtime
  5. Java and Kotlin libraries (Android package only)
"""


def read_ref(ref):
    if isinstance(ref, tuple):
        path, first, last = ref
        lines = (ROOT / path).read_text(encoding="utf-8", errors="replace").splitlines()
        return "\n".join(lines[first - 1:last])
    return (ROOT / ref).read_text(encoding="utf-8", errors="replace")


def norm(text):
    return re.sub(r"\s+", " ", text).strip()


def grouped(entries):
    """entries: list of (label, text). Returns [(labels, text)] with identical texts merged."""
    order, by_key = [], {}
    for label, text in entries:
        key = norm(text)
        if key not in by_key:
            by_key[key] = ([], text.strip("\n"))
            order.append(key)
        by_key[key][0].append(label)
    return [by_key[k] for k in order]


def section(title, entries):
    out = [f"\n\n{'=' * 100}\n{title}\n{'=' * 100}\n"]
    for labels, text in grouped(entries):
        out.append("\n" + "-" * 100 + "\n")
        out.extend(f"{label}\n" for label in labels)
        out.append("\n" + text + "\n")
    return "".join(out)


def submodule_commit(path):
    """The commit rexglue-sdk pins for one of its submodules."""
    return subprocess.run(["git", "-C", str(ROOT / "rexglue-net/rexglue-sdk"), "rev-parse", f"HEAD:{path}"],
                          check=True, capture_output=True, text=True).stdout.strip()


def wayland_copyrights(folder):
    """The <copyright> element of every protocol, with identical ones merged."""
    texts = []
    for path in sorted((ROOT / folder).glob("*.xml")):
        for text in re.findall(r"<copyright>(.*?)</copyright>", path.read_text(encoding="utf-8"), re.S):
            texts.append((path.name, html.unescape(textwrap.dedent(text.strip("\n")).rstrip())))
    if not texts:
        sys.exit(f"No Wayland protocols under {folder}; are the submodules checked out?")
    return "\n\n".join(", ".join(names) + ":\n\n" + text for names, text in grouped(texts))


def native_entries():
    entries = []
    for c in NATIVE:
        url = f" <{c['url']}>" if c.get("url") else ""
        pin = f", commit {submodule_commit(c['pin'])}" if c.get("pin") else ""
        label = f"{c['name']}{url}{pin} -- {c['spdx']}"
        texts = [read_ref(r).strip("\n") for r in c.get("files", [])]
        if c.get("wayland"):
            texts.append(wayland_copyrights(c["wayland"]))
        if c.get("text"):
            texts.append(c["text"])
        entries.append((label, "\n\n".join(texts)))
    return entries


def rust_std_entries():
    """The Rust standard library and the crates it links, all taken under MIT."""
    entries = []
    for path in sorted((TEXTS / "rust-std").glob("*-LICENSE-MIT.txt")):
        name, version = path.name.removesuffix("-LICENSE-MIT.txt").rsplit("-", 1)
        text = path.read_text(encoding="utf-8")
        label = f"{name} {version} (in the Rust standard library) -- MIT"
        if name == "rust":
            label = (f"Rust standard library {version} <https://github.com/rust-lang/rust> -- MIT, "
                     "with character tables under Unicode-3.0")
            text = text.strip("\n") + "\n\n" + (TEXTS / "rust-std/Unicode-3.0.txt").read_text(encoding="utf-8")
        entries.append((label, text))
    return entries


def cargo_entries():
    manifest = ROOT / "rexglue-net/rexglue-sdk/src/rexnet/core/Cargo.toml"
    cargo = os.environ.get("CARGO", "cargo")
    platforms = []
    for triple in RELEASE_TARGETS:
        platforms += ["--filter-platform", triple]
    meta = json.loads(subprocess.run(
        [cargo, "metadata", "--format-version", "1", "--offline", "--manifest-path", str(manifest), *platforms],
        check=True, capture_output=True, text=True).stdout)
    packages = {p["id"]: p for p in meta["packages"]}
    nodes = {n["id"]: n for n in meta["resolve"]["nodes"]}
    root = meta["resolve"]["root"]

    def proc_macro(p):
        return any("proc-macro" in t["kind"] for t in p["targets"])

    # Normal dependencies only, and nothing behind a proc-macro: those run in the compiler and
    # are not part of the shipped library.
    seen, stack = set(), [root]
    while stack:
        pid = stack.pop()
        if pid in seen:
            continue
        seen.add(pid)
        for dep in nodes[pid]["deps"]:
            if any(k["kind"] is None for k in dep["dep_kinds"]) and not proc_macro(packages[dep["pkg"]]):
                stack.append(dep["pkg"])
    seen.discard(root)

    entries, no_text, missing = [], [], []
    for pid in sorted(seen, key=lambda i: (packages[i]["name"], packages[i]["version"])):
        p = packages[pid]
        spdx = p.get("license") or "see text"
        folder = Path(p["manifest_path"]).parent
        files = sorted(f for f in folder.iterdir()
                       if f.is_file() and re.match(r"(?i)(licen[cs]e|copying|unlicense|notice|copyright)", f.name))
        # Where the crate offers MIT as one choice of an OR, ship under MIT.
        if " OR " in spdx.upper() or "/" in spdx:
            mit = [f for f in files if re.search(r"(?i)mit", f.name)]
            if mit and re.search(r"\bMIT\b", spdx):
                files = mit
        label = f"{p['name']} {p['version']} -- {spdx}"
        if p.get("repository"):
            label = f"{p['name']} {p['version']} <{p['repository']}> -- {spdx}"
        if files:
            entries.append((label, "\n\n".join(f.read_text(encoding="utf-8", errors="replace").strip("\n")
                                             for f in files)))
        elif re.search(r"\bMIT\b", spdx):
            authors = ", ".join(p.get("authors") or []) or "the crate's authors"
            no_text.append(f"{label}\n    Copyright (c) {authors}")
        else:
            missing.append(label)

    # These crates state MIT in Cargo.toml but publish no licence file, so the MIT text is printed
    # once for all of them with the authors each crate names.
    if no_text:
        entries.append(("\n".join(no_text) + "\n\n(These crates declare the MIT licence in their package "
                        "metadata without shipping its text; the standard text follows.)",
                        (TEXTS / "MIT.txt").read_text(encoding="utf-8")))
    return entries, missing


def godot_text(godot):
    SCRATCH.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=SCRATCH) as work:
        work = Path(work)
        (work / "project.godot").write_text("config_version=5\n")
        (work / "dump.gd").write_text("""extends SceneTree
func _init():
	var out := Engine.get_license_text() + "\\n"
	for c in Engine.get_copyright_info():
		out += "\\n* " + c["name"] + "\\n"
		for p in c["parts"]:
			out += "  Files: " + ", ".join(p["files"]) + "\\n"
			for cr in p["copyright"]:
				out += "  Copyright: " + cr + "\\n"
			out += "  License: " + p["license"] + "\\n"
	var info := Engine.get_license_info()
	var keys := info.keys()
	keys.sort()
	for k in keys:
		out += "\\n" + "-".repeat(100) + "\\nLicense: " + k + "\\n\\n" + info[k].strip_edges() + "\\n"
	var f := FileAccess.open("res://notices.txt", FileAccess.WRITE)
	f.store_string(out)
	f.close()
	quit()
""")
        env = dict(os.environ, TMPDIR=str(work), XDG_DATA_HOME=str(work / "xdg"),
                   XDG_CONFIG_HOME=str(work / "xdg"), XDG_CACHE_HOME=str(work / "xdg"))
        subprocess.run([str(godot), "--headless", "--path", str(work), "-s", "dump.gd"],
                       check=True, capture_output=True, env=env, timeout=300)
        version = subprocess.run([str(godot), "--version"], capture_output=True, text=True, env=env).stdout.strip()
        return version, (work / "notices.txt").read_text(encoding="utf-8")


def only_in(other, main):
    """The components and licences of one engine's text that the other's does not state word for word."""
    components = [c for c in other.split("\n* ")[1:]]
    components[-1:] = components[-1].split("\n" + "-" * 100 + "\n", 1)[:1]
    licences = other.split("\n" + "-" * 100 + "\n")[1:]
    return ("".join(f"\n* {c.rstrip()}\n" for c in components if f"\n* {c.rstrip()}\n" not in main)
            + "".join(f"\n{'-' * 100}\n{text}" for text in licences if text.rstrip() not in main))


def find_godot():
    found = sorted(glob.glob(str(ROOT / "tools/godot/Godot_v*_mono_*")), key=os.path.getmtime)
    found = [f for f in found if os.access(f, os.X_OK) and os.path.isfile(f)]
    return Path(found[-1]) if found else None


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--godot", type=Path, default=find_godot(), help="the pinned Godot .NET editor")
    ap.add_argument("--android-godot", type=Path, required=True, help="the official Godot 4.7.1 .NET editor")
    args = ap.parse_args()
    if not args.godot:
        sys.exit("No Godot editor under tools/godot; pass --godot.")

    parts = [PREAMBLE]
    parts.append(section("1. NATIVE LIBRARIES, TOOLS AND MEDIA", native_entries()))

    crates, missing = cargo_entries()
    parts.append(section("2. RUST CRATES (rexnet networking and the Rust standard library, linked into the rexglue runtime)",
                         crates + rust_std_entries()))

    version, godot = godot_text(args.godot)
    parts.append(f"\n\n{'=' * 100}\n3. GODOT ENGINE ({version}) <https://godotengine.org> -- MIT\n"
                 f"{'=' * 100}\n\nGodot Engine and the components it contains, as reported by the engine.\n\n{godot}")
    android_version, android_godot = godot_text(args.android_godot)
    parts.append(f"\n{'-' * 100}\nThe Android package contains Godot {android_version} with this repository's patches instead. "
                 f"The\ncomponents and licences it states differently:\n{only_in(android_godot, godot)}")

    versions = ", ".join(f"{version} ({where})" for version, where, _ in DOTNET_VERSIONS)
    parts.append(section(f"4. .NET RUNTIME {versions} <https://github.com/dotnet/runtime> -- MIT",
                         [(f".NET runtime {versions}", (TEXTS / "dotnet-LICENSE.txt").read_text(encoding="utf-8"))]
                         + [(f"Third-party notices of the .NET runtime {version} ({where})",
                             (TEXTS / name).read_text(encoding="utf-8")) for version, where, name in DOTNET_VERSIONS]))

    parts.append(section("5. JAVA AND KOTLIN LIBRARIES (Android package only) -- Apache-2.0",
                         [(ANDROID_LIBRARIES, (TEXTS / "Kotlin-NOTICE.txt").read_text(encoding="utf-8") + "\n"
                           + (TEXTS / "Apache-2.0.txt").read_text(encoding="utf-8"))]))

    OUT.write_text("".join(parts), encoding="utf-8")
    print(f"Wrote {OUT.relative_to(ROOT)}: {len(NATIVE)} native components, {len(crates)} crates, "
          f"Godot {version}, .NET {versions}")
    for label in missing:
        print(f"WARNING: crate ships no licence text and is not MIT; add its text by hand: {label}",
              file=sys.stderr)


if __name__ == "__main__":
    main()
