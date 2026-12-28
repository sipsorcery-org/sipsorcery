# Reference build of libvpx's VP8 codec for the SIPSorcery.VP8 port.
#
# Compiles the pinned libvpx checkout with NO SIMD and NO assembly: the
# vpx_config.h and rtcd headers in config/ come from the VP9 port's
# tools/gen_config.py (PORT_CODEC=VP8), so every rtcd entry is #defined to its
# _c kernel. That is exactly the code being ported, which makes this build the
# bit-exact oracle for it. See README.md.
#
#   cmake -S . -B build -G "Visual Studio 17 2022" -A x64
#   cmake --build build --config Release
#
#   vp8ref     the port's configuration (config/rt), CONFIG_MULTITHREAD 0
#   vp8refmt   the same with CONFIG_MULTITHREAD 1, for the threaded encoder

cmake_minimum_required(VERSION 3.20)
project(libvpx_vp8_refharness C)

set(LIBVPX_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../../../libvpx" CACHE PATH
    "Path to the libvpx checkout at the pinned commit (see README.md).")
get_filename_component(LIBVPX_DIR "${LIBVPX_DIR}" ABSOLUTE)
if(NOT EXISTS "${LIBVPX_DIR}/vp8/common/onyxc_int.h")
  message(FATAL_ERROR "LIBVPX_DIR=${LIBVPX_DIR} is not a libvpx checkout.")
endif()
set(V "${LIBVPX_DIR}")
# The synthetic content and the IVF reader are the VP9 harness's.
set(VP9H "${CMAKE_CURRENT_SOURCE_DIR}/../../libvpx-vp9-dotnet-port/refharness/src")

if(MSVC)
  add_compile_options(/nologo /W3 /fp:precise /D_CRT_SECURE_NO_WARNINGS
                      /wd4244 /wd4267 /wd4018 /wd4146 /wd4996)
  set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()

set(VPX_SRC
  vpx/src/vpx_decoder.c vpx/src/vpx_encoder.c vpx/src/vpx_codec.c vpx/src/vpx_image.c
  vpx_mem/vpx_mem.c
  vpx_scale/generic/vpx_scale.c vpx_scale/generic/yv12config.c
  vpx_scale/generic/yv12extend.c vpx_scale/generic/gen_scalers.c vpx_scale/vpx_scale_rtcd.c
  vpx_util/vpx_thread.c
  vpx_dsp/prob.c vpx_dsp/bitwriter.c vpx_dsp/psnr.c vpx_dsp/bitreader.c vpx_dsp/intrapred.c
  vpx_dsp/sad.c vpx_dsp/subtract.c vpx_dsp/sse.c vpx_dsp/sum_squares.c vpx_dsp/variance.c
  vpx_dsp/skin_detection.c vpx_dsp/vpx_dsp_rtcd.c
  vp8/common/alloccommon.c vp8/common/blockd.c vp8/common/dequantize.c vp8/common/entropy.c
  vp8/common/entropymode.c vp8/common/entropymv.c vp8/common/extend.c vp8/common/filter.c
  vp8/common/findnearmv.c vp8/common/generic/systemdependent.c vp8/common/idct_blk.c
  vp8/common/idctllm.c vp8/common/loopfilter_filters.c vp8/common/mbpitch.c vp8/common/modecont.c
  vp8/common/quant_common.c vp8/common/reconinter.c vp8/common/reconintra.c
  vp8/common/reconintra4x4.c vp8/common/rtcd.c vp8/common/setupintrarecon.c
  vp8/common/swapyv12buffer.c vp8/common/treecoder.c vp8/common/vp8_loopfilter.c
  vp8/common/vp8_skin_detection.c
  vp8/vp8_dx_iface.c vp8/decoder/dboolhuff.c vp8/decoder/decodemv.c vp8/decoder/decodeframe.c
  vp8/decoder/detokenize.c vp8/decoder/onyxd_if.c
  vp8/vp8_cx_iface.c vp8/encoder/bitstream.c vp8/encoder/boolhuff.c vp8/encoder/copy_c.c
  vp8/encoder/dct.c vp8/encoder/encodeframe.c vp8/encoder/encodeintra.c vp8/encoder/encodemb.c
  vp8/encoder/encodemv.c vp8/encoder/lookahead.c vp8/encoder/mcomp.c vp8/encoder/modecosts.c
  vp8/encoder/onyx_if.c vp8/encoder/pickinter.c vp8/encoder/picklpf.c vp8/encoder/ratectrl.c
  vp8/encoder/rdopt.c vp8/encoder/segmentation.c vp8/encoder/tokenize.c vp8/encoder/treewriter.c
  vp8/encoder/vp8_quantize.c)
list(TRANSFORM VPX_SRC PREPEND "${V}/")

add_library(vpx_rt STATIC ${VPX_SRC})
target_include_directories(vpx_rt PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/config/rt" "${V}")

set(DRIVER src/vp8ref.c src/encode_run.c src/kernels.c "${VP9H}/content.c" "${VP9H}/ivf.c" "${V}/md5_utils.c")

add_executable(vp8ref ${DRIVER})
target_link_libraries(vp8ref PRIVATE vpx_rt)
target_include_directories(vp8ref PRIVATE src "${VP9H}")

add_library(vpx_mt STATIC ${VPX_SRC} "${V}/vp8/encoder/ethreading.c" "${V}/vp8/decoder/threading.c")
target_include_directories(vpx_mt PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/config/mt" "${V}")
add_executable(vp8refmt ${DRIVER})
target_link_libraries(vp8refmt PRIVATE vpx_mt)
target_include_directories(vp8refmt PRIVATE src "${VP9H}")
