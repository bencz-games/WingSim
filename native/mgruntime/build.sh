#!/bin/bash
# Builds WingSim's MonoGame native Vulkan runtime (libmgruntime) for this machine: MonoGame's native/monogame at the
# pinned tag plus monogame-v3.8.6.patch. See README.md.
#
#   native/mgruntime/build.sh            # Linux x64/arm64 or macOS; Windows runs in CI (.github/workflows/mgruntime.yml)
#
# Output: native/mgruntime/artifacts/<rid>/libmgruntime.{so,dylib}, which WingSim.Game.Vulkan copies over the official
# runtime package's library. Low parallelism on purpose (the owner's PC freezes under full load); set JOBS to change.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
# Serialise with the other heavy builds on the owner's machine (CLAUDE.md, machine load).
if [ -d /tmp/claude-1000 ]; then exec 9>/tmp/claude-1000/wingsim-build.lock; flock 9; fi
TAG=v3.8.6
JOBS="${JOBS:-2}"
work="$here/work/MonoGame-$TAG"
case "$(uname -s)-$(uname -m)" in
  Linux-x86_64) rid=linux-x64; arch=x64; lib=libmgruntime.so ;;
  Linux-aarch64) rid=linux-arm64; arch=arm64; lib=libmgruntime.so ;;
  Darwin-*) rid=osx; arch=$( [ "$(uname -m)" = arm64 ] && echo arm64 || echo x64 ); lib=libmgruntime.dylib ;;
  *) echo "unsupported host $(uname -s)-$(uname -m); Windows builds in CI" >&2; exit 2 ;;
esac

if [ ! -d "$work/.git" ]; then
  mkdir -p "$here/work"
  git clone --depth 1 --branch "$TAG" https://github.com/MonoGame/MonoGame.git "$work"
fi
cd "$work"
git submodule update --init --depth 1 native/monogame/external/sdl2 native/monogame/external/vulkan-headers \
  native/monogame/external/volk native/monogame/external/vma native/monogame/external/faudio external/stb
git -C native/monogame/external/sdl2 submodule update --init --depth 1
# The patch applies to a clean tree; re-running the script starts from the tag again.
git checkout -- native/monogame/vulkan/MGG_Vulkan.cpp
git apply "$here/monogame-v3.8.6.patch"

# Stock effects (SpriteBatch, BasicEffect...) compiled for Vulkan as headers, as MonoGame's CI does.
mgfxc="$here/work/tools/mgfxc"
[ -x "$mgfxc" ] || dotnet tool install dotnet-mgfxc --version "${TAG#v}" --tool-path "$here/work/tools"
for fx in MonoGame.Framework/Platform/Graphics/Effect/Resources/*.fx; do
  name=$(basename "$fx" .fx)
  (cd native/monogame/vulkan && "$mgfxc" "$work/$fx" "$name.vk.mgfxo.h" /Profile:Vulkan > /dev/null)
done

cd native/monogame
S=external/sdl2/sdl
if [ ! -f "$S/build/libSDL2.a" ]; then
  cmake -S "$S" -B "$S/build" -DSDL_STATIC=ON -DSDL_SHARED=OFF -DSDL_TEST=OFF -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON > /dev/null
  nice -n 10 cmake --build "$S/build" --config Release -j "$JOBS" > /dev/null
fi
if [ ! -f external/faudio/build/libFAudio.a ]; then
  cmake -S external/faudio -B external/faudio/build -DBUILD_SHARED_LIBS=OFF -DBUILD_SDL3=OFF \
    -DCMAKE_C_STANDARD_INCLUDE_DIRECTORIES="$PWD/$S/include" -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON > /dev/null
  nice -n 10 cmake --build external/faudio/build --config Release -j "$JOBS" > /dev/null
fi
# Vulkan headers come from the submodule; VULKAN_SDK only adds an include path on Linux (MoltenVK on macOS).
export VULKAN_SDK="${VULKAN_SDK:-/usr}"
premake5 --mg-arch="$arch" gmake > /dev/null
nice -n 10 make config=release desktopvk -j "$JOBS" > /dev/null

built=$(find "$work/Artifacts/native/mgruntime/desktopvk" -name "$lib" | head -1)
mkdir -p "$here/artifacts/$rid"
cp "$built" "$here/artifacts/$rid/$lib"
echo "built $here/artifacts/$rid/$lib"
