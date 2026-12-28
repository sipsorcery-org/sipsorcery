#!/usr/bin/env bash
# reference.sh: decodes the test streams with the C and writes reference/*.tsv, which the
# tests compare the port with. Run build.sh first.
set -euo pipefail
cd "$(dirname "$0")/.."
v=../../../test/SIPSorcery.AV1.TestVectors/TestVectors
mkdir -p ../reference
build/ref/Release/av1ref.exe decode $v ../reference/decode.tsv
build/ref/Release/av1ref.exe damage $v ../reference/damage.tsv
