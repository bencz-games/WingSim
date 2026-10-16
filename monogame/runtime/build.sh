#!/bin/bash
# Builds WingSim's MonoGame native Vulkan runtime (libmgruntime) from the vendored source in src/ (MonoGame v3.8.6's
# native/monogame with WingSim's changes, see README.md) and writes it to bin/<rid>/, where the Vulkan game picks it up.
#
#   monogame/runtime/build.sh            # Linux x64/arm64 or macOS; Windows builds in CI (.github/workflows/mgruntime.yml)
#
# SDL2 and FAudio are fetched at the commits of externals.txt into src/external (git-ignored) and built statically; the
# rest is committed. Low parallelism on purpose (the owner's PC freezes under full load); set JOBS to change.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
# Serialise with the other heavy builds on the owner's machine (CLAUDE.md, machine load).
if [ -d /tmp/claude-1000 ]; then exec 9>/tmp/claude-1000/wingsim-build.lock; flock 9; fi
JOBS="${JOBS:-2}"
case "$(uname -s)-$(uname -m)" in
  Linux-x86_64) rid=linux-x64; arch=x64; lib=libmgruntime.so ;;
  Linux-aarch64) rid=linux-arm64; arch=arm64; lib=libmgruntime.so ;;
  Darwin-*) rid=osx; arch=$( [ "$(uname -m)" = arm64 ] && echo arm64 || echo x64 ); lib=libmgruntime.dylib ;;
  *) echo "unsupported host $(uname -s)-$(uname -m); Windows builds in CI" >&2; exit 2 ;;
esac
src="$here/src"
nice_() { if command -v nice > /dev/null; then nice -n 10 "$@"; else "$@"; fi; }

# Fetched dependencies, at the pinned commits.
grep -v '^#' "$here/externals.txt" | while read -r name mode path commit _licence url; do
  [ "$mode" = fetched ] || continue
  dir="$src/$path"
  if [ "$(git -C "$dir" rev-parse HEAD 2>/dev/null || true)" != "$commit" ]; then
    rm -rf "$dir"
    mkdir -p "$dir"
    git -C "$dir" init -q
    git -C "$dir" remote add origin "$url"
    git -C "$dir" fetch -q --depth 1 origin "$commit"
    git -C "$dir" checkout -q FETCH_HEAD
    echo "fetched $name $commit"
  fi
done

S="$src/external/sdl2/sdl"
if [ ! -f "$S/build/libSDL2.a" ]; then
  cmake -S "$S" -B "$S/build" -DSDL_STATIC=ON -DSDL_SHARED=OFF -DSDL_TEST=OFF -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON > /dev/null
  nice_ cmake --build "$S/build" --config Release -j "$JOBS" > /dev/null
fi
F="$src/external/faudio"
if [ ! -f "$F/build/libFAudio.a" ]; then
  cmake -S "$F" -B "$F/build" -DBUILD_SHARED_LIBS=OFF -DBUILD_SDL3=OFF \
    -DCMAKE_C_STANDARD_INCLUDE_DIRECTORIES="$S/include" -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON > /dev/null
  nice_ cmake --build "$F/build" --config Release -j "$JOBS" > /dev/null
fi

# The runtime. The Vulkan headers are vendored (premake adds $VULKAN_SDK/include, so point it there: a system volk or
# Vulkan header must not shadow the pinned ones). On macOS VULKAN_SDK is the Vulkan SDK with MoltenVK.
if [ "$rid" != osx ]; then export VULKAN_SDK="$src/external/vulkan-headers"; fi
cd "$src"
premake5 --mg-arch="$arch" gmake > /dev/null
nice_ make config=release desktopvk -j "$JOBS" > /dev/null

built=$(find "$here/build/desktopvk" -name "$lib" | head -1)
mkdir -p "$here/bin/$rid"
cp "$built" "$here/bin/$rid/$lib"
echo "built $here/bin/$rid/$lib"
