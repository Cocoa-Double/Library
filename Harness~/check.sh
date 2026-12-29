#!/usr/bin/env bash
# 작업할 때마다 돌리는 기본 검사: 모든 구성 컴파일 + 에디터 구성 테스트. 실패하면 종료 코드 1.
#   bash "Harness~/check.sh"            # 전체(약 4~5분)
#   bash "Harness~/check.sh" quick      # device-editor 컴파일 + 테스트만(약 2분)
set -e
H="$(cd "$(dirname "$0")" && pwd)"
OUT="${COCOALIB_OUT:-/tmp/cocoalib-build-$(basename "$(dirname "$H")")}"
if [ "$1" = "quick" ]; then
  exec python3 "$H/build.py" --out "$OUT" --config device-editor --test
fi
python3 "$H/build.py" --out "$OUT" --test --samples
