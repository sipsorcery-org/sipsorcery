#!/usr/bin/env bash
# make_streams.sh <sources> <out dir>: the test streams, from make_sources.py's clips with
# the C encoder build.sh makes. Each line of the table is a stream, its clip and aomenc's
# options. After it, streams with temporal and spatial layers from libaom's svc_encoder_rtc.
set -uo pipefail
export MSYS2_ARG_CONV_EXCL="--"
src=$1 out=$2
here=$(cd "$(dirname "$0")/.." && pwd)
enc="$here/build/enc/RelWithDebInfo/aomenc.exe"
mkdir -p "$out"
q='--end-usage=q --cq-level='
export enc src out
table() { cat <<T
# name          clip    options
good            nat     --cpu-used=1 ${q}40
good_cpu0       nat     --cpu-used=0 ${q}48 --limit=10
good_hiq        nat     --cpu-used=2 ${q}10 --limit=6
good_lowq       natb    --cpu-used=2 ${q}58
good_big        big     --cpu-used=3 ${q}45
fade            fade    --cpu-used=1 ${q}35
cut             cut     --cpu-used=2 ${q}40
twopass         nat     --cpu-used=2 --passes=2 --target-bitrate=150 --auto-alt-ref=1 --lag-in-frames=19
altref          natb    --cpu-used=2 --passes=2 ${q}40 --lag-in-frames=16 --enable-fwd-kf=1 --kf-max-dist=10
overlay         nat     --cpu-used=1 --passes=2 ${q}30 --lag-in-frames=19 --enable-overlay=1 --arnr-strength=6
rt5             natb    --rt --cpu-used=5 --end-usage=cbr --target-bitrate=300 --lag-in-frames=0
rt7             natb    --rt --cpu-used=7 --end-usage=cbr --target-bitrate=300 --lag-in-frames=0 --aq-mode=3
rt10            big     --rt --cpu-used=10 --end-usage=cbr --target-bitrate=500 --lag-in-frames=0 --aq-mode=3 --tile-columns=1
rt_err          nat     --rt --cpu-used=8 --end-usage=cbr --target-bitrate=120 --lag-in-frames=0 --error-resilient=1
rt_screen       scr     --rt --cpu-used=8 --end-usage=cbr --target-bitrate=200 --lag-in-frames=0 --tune-content=screen
screen          scr     --cpu-used=1 ${q}30 --tune-content=screen
screen_ll       scr     --cpu-used=2 --lossless=1 --tune-content=screen --limit=6
screen_intra    scr     --cpu-used=1 ${q}20 --tune-content=screen --kf-max-dist=0 --limit=4
screen_444      scr444  --cpu-used=1 ${q}25 --tune-content=screen --i444 --profile=1
lossless        nat     --cpu-used=2 --lossless=1 --limit=4
sb128           big     --cpu-used=2 ${q}40 --sb-size=128 --limit=6
sb64            natb    --cpu-used=2 ${q}40 --sb-size=64
sb128_tiles     big     --cpu-used=3 ${q}45 --sb-size=128 --tile-columns=2 --tile-rows=1
tiles64         big     --cpu-used=3 ${q}45 --sb-size=64 --tile-columns=2 --tile-rows=2
tilegroups      big     --cpu-used=3 ${q}40 --sb-size=64 --tile-columns=2 --tile-rows=2 --num-tile-groups=4
nofilter        nat     --cpu-used=2 ${q}40 --enable-cdef=0 --enable-restoration=0 --loopfilter-control=0
restore         natb    --cpu-used=1 ${q}50 --enable-restoration=1 --enable-cdef=0
restore_cdef    natb    --cpu-used=1 ${q}35 --enable-restoration=1 --enable-cdef=1 --sb-size=64
noobmc          nat     --cpu-used=1 ${q}40 --enable-obmc=0 --enable-warped-motion=0 --enable-global-motion=0
timing          nat     --rt --cpu-used=7 --lag-in-frames=0 ${q}40 --timing-info=model --limit=6
timing_equal    nat     --cpu-used=3 ${q}45 --timing-info=constant --limit=6
sframe          nat     --rt --cpu-used=7 --lag-in-frames=0 ${q}40 --sframe-dist=4 --sframe-mode=1 --error-resilient=1
warp            nat     --cpu-used=0 ${q}25 --enable-obmc=0 --limit=8
masks           natb    --cpu-used=0 ${q}35 --limit=8 --enable-dist-wtd-comp=0
distwtd         nat     --cpu-used=0 ${q}30 --limit=10 --enable-masked-comp=0
smallparts      nat     --cpu-used=1 ${q}20 --max-partition-size=16 --limit=6
bigparts        natb    --cpu-used=1 ${q}55 --min-partition-size=32
txsmall         nat     --cpu-used=1 ${q}20 --enable-tx64=0 --enable-rect-tx=0 --limit=6
reducedtx       nat     --cpu-used=1 ${q}25 --reduced-tx-type-set=1 --limit=6
fulltx          nat     --cpu-used=0 ${q}12 --limit=3
qm              nat     --cpu-used=2 ${q}35 --enable-qm=1 --qm-min=2 --qm-max=12
qm_444          nat444  --cpu-used=2 ${q}30 --enable-qm=1 --qm-min=0 --qm-max=8 --i444 --profile=1
aq1             nat     --cpu-used=2 --end-usage=vbr --target-bitrate=150 --aq-mode=1
aq2             nat     --cpu-used=2 --end-usage=vbr --target-bitrate=150 --aq-mode=2
deltaq          nat     --cpu-used=2 ${q}40 --deltaq-mode=2 --delta-lf-mode=1
deltaq1         natb    --cpu-used=2 ${q}40 --deltaq-mode=1 --delta-lf-mode=1 --enable-tpl-model=1
superres        natb    --cpu-used=2 ${q}40 --superres-mode=1 --superres-denominator=13 --superres-kf-denominator=11
superres16      natb    --cpu-used=2 ${q}45 --superres-mode=1 --superres-denominator=16 --superres-kf-denominator=16 --enable-restoration=1
superres_rand   natb    --cpu-used=3 ${q}40 --superres-mode=2
superres_tiles  big     --cpu-used=3 ${q}40 --superres-mode=1 --superres-denominator=14 --sb-size=64 --tile-columns=1
resize          natb    --cpu-used=2 ${q}40 --resize-mode=1 --resize-denominator=12 --resize-kf-denominator=9
resize_rand     natb    --cpu-used=2 ${q}40 --resize-mode=2
resize_super    natb    --cpu-used=3 ${q}40 --resize-mode=2 --superres-mode=2
grain1          nat     --cpu-used=3 ${q}40 --film-grain-test=1 --limit=8
grain2          nat     --cpu-used=3 ${q}40 --film-grain-test=2 --limit=8
grain5          nat     --cpu-used=3 ${q}40 --film-grain-test=5 --limit=8
grain8          natb    --cpu-used=3 ${q}40 --film-grain-test=8 --limit=6
grain13         nat     --cpu-used=3 ${q}40 --film-grain-test=13 --limit=6
grain16         nat     --cpu-used=3 ${q}40 --film-grain-test=16 --limit=6
grain_444       nat444  --cpu-used=3 ${q}40 --film-grain-test=7 --limit=6 --i444 --profile=1
mono            nat     --cpu-used=2 ${q}40 --monochrome
mono_grain      nat     --cpu-used=3 ${q}40 --monochrome --film-grain-test=3 --limit=6
i444            nat444  --cpu-used=1 ${q}35 --i444 --profile=1
i422            nat422  --cpu-used=1 ${q}35 --i422 --profile=2
sframe          nat     --rt --cpu-used=6 ${q}40 --lag-in-frames=0 --sframe-dist=5 --sframe-mode=1
frameparallel   nat     --cpu-used=2 ${q}40 --frame-parallel=1 --cdf-update-mode=0
cdfsome         nat     --cpu-used=2 ${q}40 --cdf-update-mode=2
noorderhint     nat     --cpu-used=2 ${q}40 --enable-order-hint=0
norefmvs        nat     --cpu-used=2 ${q}40 --enable-ref-frame-mvs=0
still           nat     --cpu-used=1 ${q}30 --limit=1
still_full      nat     --cpu-used=1 ${q}30 --limit=1 --full-still-picture-hdr
allintra        nat     --allintra --cpu-used=2 ${q}30 --limit=4
allintra_scr    scr     --allintra --cpu-used=1 ${q}30 --limit=3 --tune-content=screen
timing          nat     --cpu-used=4 ${q}45 --timing-info=model --limit=8
size1x1         s1x1    --cpu-used=1 ${q}30
size2x2         s2x2    --cpu-used=1 ${q}30
size3x5         s3x5    --cpu-used=1 ${q}30
size8x8         s8x8    --cpu-used=1 ${q}30
size10x66       s10x66  --cpu-used=1 ${q}30
size66x10       s66x10  --cpu-used=1 ${q}30
size17x33       s17x33  --cpu-used=1 ${q}30
size64x64       s64x64  --cpu-used=1 ${q}30
size65x130      s65x130 --cpu-used=1 ${q}35
size99x101      s99x101 --cpu-used=1 ${q}35
size130x65      s130x65 --cpu-used=1 ${q}35
T
}
one() {
  read -r name clip opts <<< "$1"
  [[ -z ${only:-} || $name == $only ]] || exit 0
  if ! "$enc" --ivf -q -y -D --disable-warnings --threads=1 $opts -o "$out/$name.ivf" "$src/$clip.y4m" > "$out/$name.log" 2>&1; then
    echo "FAILED $name: $(tail -n 1 "$out/$name.log")"; rm -f "$out/$name.ivf"
  else rm -f "$out/$name.log"; fi
}
export -f one
table | grep -v '^#' | tr '\n' '\0' | xargs -0 -P "${JOBS:-12}" -I{} bash -c 'one "$1"' _ {}

# Layers. svc_encoder_rtc writes each layer's frame as its own IVF frame; merge_layers.py
# puts those of one time into one temporal unit, as an RTP receiver does.
layers() { # name clip w h spatial temporal mode scales bitrates total
  [[ -z ${only:-} || $1 == "$only" ]] || return 0
  "$here/build/enc/RelWithDebInfo/svc_encoder_rtc.exe" --output="$out/$1.tmp" --width=$3 --height=$4 --timebase=1/30 \
    --kf-dist=100 --target-bitrate=${10} --spatial-layers=$5 --temporal-layers=$6 --layering-mode=$7 --scale-factors=$8 \
    --bitrates=$9 --speed=7 --threads=1 --test-decode=0 --min-q=2 --max-q=58 --aqmode=1 --drop-frame=0 "$src/$2.y4m" > "$out/$1.log" 2>&1 \
    && python "$here/scripts/merge_layers.py" "$out/$1.tmp" "$out/$1.ivf" && rm -f "$out/$1.log" || echo "FAILED $1"
  rm -f "$out/$1".tmp*
}
layers l1t3 natb 320 192 1 3 2 1/1 120,200,300 300
layers l2t1 natb 320 192 2 1 5 1/2,1/1 120,400 520
layers l3t1 big 640 384 3 1 6 1/4,1/2,1/1 80,250,700 1030
layers l3t3 big 640 384 3 3 9 1/4,1/2,1/1 60,80,100,120,170,220,300,450,580 900
