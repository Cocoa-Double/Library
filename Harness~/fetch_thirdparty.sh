#!/usr/bin/env bash
# 선택 패키지의 실제 소스를 받아 하네스가 스텁 대신 컴파일하게 한다. 받는 곳: ${COCOALIB_THIRDPARTY:-/home/claude/harness/tp}
# GitHub·npm 만 쓴다(Unity 레지스트리·NuGet 은 막혀 있어도 됨). 이미 받은 폴더는 건너뛴다.
set -e
TP="${COCOALIB_THIRDPARTY:-/home/claude/harness/tp}"
mkdir -p "$TP" && cd "$TP"
clone() { # <저장소> <폴더> [브랜치/태그]
  [ -d "$2" ] && return 0
  if [ -n "$3" ]; then git clone -q --depth 1 --branch "$3" "https://github.com/$1" "$2"; else git clone -q --depth 1 "https://github.com/$1" "$2"; fi
}
clone Cysharp/UniTask unitask
clone needle-mirror/com.unity.addressables addressables 2.11.2
clone needle-mirror/com.unity.localization localization 1.5.14
clone needle-mirror/com.unity.mobile.notifications notifications
clone AppLovin/AppLovin-MAX-Unity-Plugin applovin
clone Demigiant/dotween dotween
if [ ! -d spine ]; then
  git clone -q --depth 1 --filter=blob:none --sparse https://github.com/EsotericSoftware/spine-runtimes spine
  (cd spine && git sparse-checkout set spine-csharp/src spine-unity/Assets/Spine/Runtime spine-unity/Assets/Spine/package.json)
fi
if [ ! -d primetween ]; then
  V=$(npm view com.kyrylokuzyk.primetween version)
  npm pack "com.kyrylokuzyk.primetween@$V" >/dev/null
  mkdir primetween && tar xzf com.kyrylokuzyk.primetween-*.tgz -C primetween && rm com.kyrylokuzyk.primetween-*.tgz
fi
echo "제3자 소스 준비 완료: $TP"
