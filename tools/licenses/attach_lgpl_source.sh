#!/usr/bin/env bash
# Packs the source of FFmpeg and libmspack (LGPL-2.1) as this commit builds them, and attaches it to
# a release. Both are linked statically into our libraries, so every release carries this archive.
#
#   attach_lgpl_source.sh <folder> [release tag]     without a tag it only packs
#
# The name holds a hash of the contents: the platforms of one release share one archive, and a
# nightly package kept from an earlier night keeps the archive it was built from.
# With a tag it needs GH_TOKEN and GH_REPO.
set -euo pipefail

out=$(mkdir -p "$1" && cd "$1" && pwd)
tag=${2:-}
cd "$(dirname "${BASH_SOURCE[0]}")/../.."

sdk=rexglue-net/rexglue-sdk
shadow=rexglue-net/shadow/rexglue-sdk

# <repository> <path in it>...: the libraries, then everything that configures and compiles them.
parts=(
	"$sdk/thirdparty/FFmpeg ."
	"$sdk/thirdparty/libmspack ."
	"$sdk LICENSE CMakeLists.txt cmake thirdparty/CMakeLists.txt thirdparty/ffmpeg-overlay"
	". LICENSE CMakeLists.txt CMakePresets.json cmake src/binkdecode src/xmadecode $shadow/CMakeLists.txt $shadow/cmake $shadow/thirdparty/CMakeLists.txt"
)

hash=$(for part in "${parts[@]}"; do
	read -r repo paths <<< "$part"
	# shellcheck disable=SC2086 # The paths hold no spaces.
	if [ "$paths" = . ]; then git -C "$repo" rev-parse 'HEAD^{tree}'; else git -C "$repo" ls-tree HEAD $paths; fi
done | sha256sum | cut -c1-10)
name=lgpl-source-ffmpeg-libmspack-$hash

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/$name"
for part in "${parts[@]}"; do
	read -r repo paths <<< "$part"
	mkdir -p "$work/$name/$repo"
	# shellcheck disable=SC2086
	git -C "$repo" archive HEAD $paths | tar -x -C "$work/$name/$repo"
done

cat > "$work/$name/README.txt" << EOF
Source of the LGPL-2.1 libraries in Return to Albion, with the files that configure and build them.

  FFmpeg      $sdk/thirdparty/FFmpeg      $(git -C "$sdk/thirdparty/FFmpeg" rev-parse HEAD)
  libmspack   $sdk/thirdparty/libmspack   $(git -C "$sdk/thirdparty/libmspack" rev-parse HEAD)

They are linked statically into librefii_binkdecode, librefii_xmadecode and the ReXGlue runtime. To use
a modified version, get the complete Return to Albion source of the same version with its submodules,
replace these two folders and build it as its README describes.
EOF

archive=$out/$name.tar.xz
tar -C "$work" --sort=name --owner=0 --group=0 --numeric-owner --mtime=@0 -c "$name" | xz -T0 -6 > "$archive"
echo "Packed $archive ($(du -h "$archive" | cut -f1))"
[ -n "$tag" ] || exit 0

attached() {
	gh release view "$tag" --json assets --jq '.assets[].name' | grep -qxF "$name.tar.xz"
}
# Another platform may attach the same archive at the same moment; then the upload fails and the check passes.
for _ in 1 2 3; do
	if attached || gh release upload "$tag" "$archive"; then
		exit 0
	fi
	sleep 10
done
attached
