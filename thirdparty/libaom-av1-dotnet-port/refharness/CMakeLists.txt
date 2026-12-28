# The reference tool for the SIPSorcery.AV1 decoder: src/av1ref.c on the decoder-only, C-only
# libaom that build.sh puts in build/dec. Run build.sh, which builds both.
cmake_minimum_required(VERSION 3.20)
project(libaom_av1_refharness C)

set(AOM_DIR "C:/dev/aom" CACHE PATH "The libaom checkout at the pinned commit (see README.md).")
set(DEC "${CMAKE_CURRENT_SOURCE_DIR}/build/dec")
# The IVF reader is the VP9 harness's.
set(VP9H "${CMAKE_CURRENT_SOURCE_DIR}/../../libvpx-vp9-dotnet-port/refharness/src")

add_compile_options(/nologo /W3 /D_CRT_SECURE_NO_WARNINGS /wd4244 /wd4267)
add_executable(av1ref src/av1ref.c "${VP9H}/ivf.c" "${AOM_DIR}/common/md5_utils.c")
target_include_directories(av1ref PRIVATE "${VP9H}" "${DEC}" "${AOM_DIR}")
target_link_libraries(av1ref PRIVATE "${DEC}/Release/aom.lib")
