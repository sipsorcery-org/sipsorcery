#!/usr/bin/env bash
# Builds, from the libaom checkout (default C:/dev/aom) into refharness/build:
#   dec     the port's configuration: decoder only, C kernels, 8-bit. The oracle.
#   enc     the full encoder (C kernels), aomenc and svc_encoder_rtc, which make the test streams
#           (RelWithDebInfo: MSVC 19.4x's Release build of it crashes in the good quality modes).
#   av1ref  the reference tool (src/av1ref.c) on dec.
# and copies dec's generated headers to config/dec, which the translation reads.
set -euo pipefail
cd "$(dirname "$0")"
aom=${1:-C:/dev/aom}
common=(-DAOM_TARGET_CPU=generic -DENABLE_TESTS=0 -DENABLE_DOCS=0 -DENABLE_TOOLS=0 -DENABLE_EXAMPLES=1 -DCONFIG_MULTITHREAD=1 -DCONFIG_LIBYUV=0
        -DCONFIG_WEBM_IO=0 -DCONFIG_HIGHWAY=0 -DCONFIG_RUNTIME_CPU_DETECT=0 -DCONFIG_TUNE_VMAF=0)
cmake -S "$aom" -B build/dec -G "Visual Studio 17 2022" -A x64 "${common[@]}" -DCONFIG_AV1_ENCODER=0 -DCONFIG_AV1_HIGHBITDEPTH=0 -DCONFIG_MULTITHREAD=1 > build-dec.log
cmake -S "$aom" -B build/enc -G "Visual Studio 17 2022" -A x64 "${common[@]}" -DCONFIG_AV1_HIGHBITDEPTH=0 > build-enc.log
cmake --build build/dec --config Release --target aom -- -m >> build-dec.log
cmake --build build/enc --config RelWithDebInfo --target aomenc aomdec svc_encoder_rtc -- -m >> build-enc.log
cp build/dec/config/{aom_config.h,aom_version.h,av1_rtcd.h,aom_dsp_rtcd.h,aom_scale_rtcd.h} config/dec
if [ -f src/av1ref.c ]; then
  cmake -S . -B build/ref -G "Visual Studio 17 2022" -A x64 -DAOM_DIR="$aom" > build-ref.log
  cmake --build build/ref --config Release >> build-ref.log
fi
