#!/usr/bin/env bash
# 클라우드(리눅스) 세션에서 하네스 도구를 준비한다. 여러 번 돌려도 된다.
#  1) mono-devel(netstandard 파사드, mono 런타임)  2) Roslyn 3.9(C# 9) — github.com/mono/roslyn-binaries
#  3) 선택 패키지 실제 소스(fetch_thirdparty.sh)
# Unity DLL(참조 폴더)은 사용자 PC 에서 가져와야 한다 — GUIDE.md "참조 DLL 준비" 참고.
set -e
H="$(cd "$(dirname "$0")" && pwd)"
ROOT_DIR="${COCOALIB_HARNESS_HOME:-/home/claude/harness}"
mkdir -p "$ROOT_DIR"
if ! ls /usr/lib/mono/4.5/Facades/netstandard.dll >/dev/null 2>&1; then
  (apt-get install -y -q mono-devel >/dev/null 2>&1) || (apt-get update -q >/dev/null 2>&1 && apt-get install -y -q mono-devel >/dev/null)
fi
if [ ! -f "$ROOT_DIR/roslyn/csc.exe" ]; then
  rm -rf /tmp/roslyn-binaries
  git clone -q --depth 1 --filter=blob:none --sparse https://github.com/mono/roslyn-binaries /tmp/roslyn-binaries
  (cd /tmp/roslyn-binaries && git sparse-checkout set Microsoft.Net.Compilers/3.9.0)
  cp -r /tmp/roslyn-binaries/Microsoft.Net.Compilers/3.9.0 "$ROOT_DIR/roslyn"
fi
COCOALIB_THIRDPARTY="${COCOALIB_THIRDPARTY:-$ROOT_DIR/tp}" bash "$H/fetch_thirdparty.sh"
if [ ! -f "$ROOT_DIR/refs/UnityEngine.CoreModule.dll" ]; then
  echo "참조 DLL 이 아직 없습니다: $ROOT_DIR/refs — GUIDE.md 의 '참조 DLL 준비' 대로 사용자 PC 에서 가져오세요."
else
  echo "하네스 준비 완료. 검사: bash \"$H/check.sh\""
fi
