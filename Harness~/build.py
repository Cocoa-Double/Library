#!/usr/bin/env python3
"""CocoaLib 컴파일 하네스.

저장소의 asmdef 를 읽어 Unity 가 하는 것과 같은 방식으로 어셈블리별 소스·참조·정의를 정하고,
mcs 로 의존 순서대로 컴파일한다. 여러 구성(에디터/플레이어, 선택 패키지 있음/없음)을 한 번에 돈다.

  python3 Harness~/build.py --refs <참조 DLL 폴더> [--config 이름 ...] [--out 출력폴더] [-v]

참조 폴더 구조(GUIDE.md 6장):
  <refs>/            UnityEngine*.dll (Editor/Data/Managed/UnityEngine/ 의 엔진 모듈)
  <refs>/editor/     UnityEditor.dll, UnityEditor.*Module.dll, Newtonsoft.Json.dll, Microsoft.CSharp.dll
  <refs>/bcl/        Unity 의 .NET Standard 2.1 참조(netstandard.dll + 호환 shim)
  <refs>/pkg/        Library/ScriptAssemblies 와 PackageCache 의 DLL (UnityEngine.UI, TMP, TestRunner, HybridCLR, nunit, Mono.Cecil, InputSystem ...)
선택 패키지(UniTask, Addressables, Localization, Spine, DOTween, PrimeTween, Mobile Notifications, AppLovin)는
fetch_thirdparty.sh 가 받은 실제 소스로 먼저 컴파일하고, 받을 수 없는 것(Firebase Messaging, Localization Editor)은
Harness~/stubs/<어셈블리>.cs 시그니처 스텁을 쓴다.
"""
import argparse
import glob
import json
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
HERE = os.path.dirname(os.path.abspath(__file__))

# 패키지 이름 → (패키지 버전, 그 패키지가 제공하는 어셈블리 이름들)
# 버전은 versionDefines 식 평가에 쓴다.
PACKAGES = {
    "com.cysharp.unitask": ("2.5.10", ["UniTask", "UniTask.Addressables"]),
    "com.unity.addressables": ("2.3.1", ["Unity.Addressables", "Unity.ResourceManager"]),
    "com.unity.localization": ("1.5.4", ["Unity.Localization", "Unity.Localization.Editor"]),
    "com.esotericsoftware.spine.spine-unity": ("4.3.128", ["spine-csharp", "spine-unity"]),
    "com.demigiant.dotween": ("1.2.0", ["DOTween"]),
    "com.kyrylokuzyk.primetween": ("1.3.0", ["PrimeTween.Runtime"]),
    "com.google.firebase.messaging": ("12.0.0", ["Firebase.Messaging"]),
    "com.unity.mobile.notifications": ("2.4.0", ["Unity.Notifications.Android", "Unity.Notifications.iOS"]),
    "com.applovin.mediation.ads": ("8.0.0", ["MaxSdk.Scripts"]),
    "com.unity.nuget.newtonsoft-json": ("3.2.1", []),
    # 실제 DLL 이 있는 패키지
    "com.unity.ugui": ("2.0.0", ["UnityEngine.UI", "Unity.TextMeshPro"]),
    "com.unity.inputsystem": ("1.14.0", ["Unity.InputSystem"]),
    "com.unity.modules.physics2d": ("1.0.0", []),
    "com.unity.nuget.mono-cecil": ("1.11.5", []),
    "com.code-philosophy.hybridclr": ("10.0.0", ["HybridCLR.Runtime", "HybridCLR.Editor"]),
    "com.unity.test-framework": ("1.5.1", ["UnityEngine.TestRunner", "UnityEditor.TestRunner"]),
}
STUB_PACKAGES = [
    "com.cysharp.unitask", "com.unity.addressables", "com.unity.localization",
    "com.esotericsoftware.spine.spine-unity", "com.demigiant.dotween", "com.kyrylokuzyk.primetween",
    "com.google.firebase.messaging", "com.unity.mobile.notifications", "com.applovin.mediation.ads",
]
# 사용자의 실제 Unity 프로젝트(D:\Hobby\Lib)에 깔린 패키지
DEVICE_PACKAGES = [
    "com.unity.ugui", "com.unity.inputsystem", "com.unity.modules.physics2d",
    "com.unity.nuget.mono-cecil", "com.code-philosophy.hybridclr", "com.unity.test-framework",
]
ALL_PACKAGES = list(PACKAGES.keys())

UNITY_VERSION_DEFINES = ["UNITY_6000_0_OR_NEWER", "UNITY_6000_3_OR_NEWER", "UNITY_2022_3_OR_NEWER",
                         "UNITY_2021_3_OR_NEWER", "UNITY_2020_3_OR_NEWER", "UNITY_ASSERTIONS",
                         "NET_STANDARD_2_1", "NET_STANDARD", "CSHARP_7_3_OR_NEWER", "ENABLE_INPUT_SYSTEM",
                         "ENABLE_LEGACY_INPUT_MANAGER"]

CONFIGS = {
    # 사용자의 실제 프로젝트와 같은 패키지 구성의 Windows 에디터
    "device-editor": dict(editor=True, packages=DEVICE_PACKAGES, tests=True,
                          defines=["UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_STANDALONE_WIN", "UNITY_STANDALONE",
                                   "ENABLE_MONO", "DEVELOPMENT_BUILD"]),
    # 선택 패키지를 모두 깐 에디터(스텁)
    "full-editor": dict(editor=True, packages=ALL_PACKAGES, tests=True,
                        defines=["UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_STANDALONE_WIN", "UNITY_STANDALONE",
                                 "ENABLE_MONO", "DEVELOPMENT_BUILD", "COCOALIB_LOCALIZATION_PRELOAD"]),
    # 모든 패키지 + Android IL2CPP 릴리스 플레이어
    "full-android-il2cpp": dict(editor=False, packages=ALL_PACKAGES, tests=False,
                                defines=["UNITY_ANDROID", "ENABLE_IL2CPP"]),
    # 선택 패키지 없음 + iOS IL2CPP 개발 빌드
    "min-ios-il2cpp": dict(editor=False, packages=["com.unity.modules.physics2d"], tests=False,
                           defines=["UNITY_IOS", "ENABLE_IL2CPP", "DEVELOPMENT_BUILD"]),
    # UniTask 만 빼고 모든 패키지 — Localization·Patch 등의 Task 분기(#else)를 컴파일한다
    "notask-editor": dict(editor=True, packages=[p for p in ALL_PACKAGES if p != "com.cysharp.unitask"], tests=False,
                          defines=["UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_STANDALONE_WIN", "UNITY_STANDALONE",
                                   "ENABLE_MONO", "DEVELOPMENT_BUILD", "COCOALIB_LOCALIZATION_PRELOAD"]),
    "notask-android-il2cpp": dict(editor=False, packages=[p for p in ALL_PACKAGES if p != "com.cysharp.unitask"],
                                  tests=False, defines=["UNITY_ANDROID", "ENABLE_IL2CPP"]),
    # 모든 패키지 + Windows Mono 플레이어(데스크톱 펫)
    "full-win-mono": dict(editor=False, packages=ALL_PACKAGES, tests=False,
                          defines=["UNITY_STANDALONE_WIN", "UNITY_STANDALONE", "ENABLE_MONO", "COCOALIB_WINDOWS_POWER"]),
}
DEFAULT_CONFIGS = list(CONFIGS.keys())


def load_json(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def parse_version(v):
    parts = re.findall(r"\d+", v)
    return tuple(int(p) for p in parts[:3]) + (0,) * (3 - len(parts[:3]))


def version_matches(expr, version):
    """Unity versionDefines 식: 빈 식=항상, '1.2.0' = 이상, '[a,b)' 등 구간."""
    expr = expr.strip()
    if not expr:
        return True
    v = parse_version(version)
    m = re.match(r"^([\[\(])\s*([^,]*)\s*,\s*([^\]\)]*)\s*([\]\)])$", expr)
    if m:
        lo_inc, lo, hi, hi_inc = m.group(1) == "[", m.group(2), m.group(3), m.group(4) == "]"
        if lo and (v < parse_version(lo) if lo_inc else v <= parse_version(lo)):
            return False
        if hi and (v > parse_version(hi) if hi_inc else v >= parse_version(hi)):
            return False
        return True
    m = re.match(r"^\[([^\]]+)\]$", expr)
    if m:
        return v == parse_version(m.group(1))
    return v >= parse_version(expr)


class Asm:
    def __init__(self, path):
        self.path = path
        self.dir = os.path.dirname(path)
        d = load_json(path)
        self.name = d["name"]
        self.refs = [r for r in d.get("references", [])]
        self.include = d.get("includePlatforms", [])
        self.constraints = d.get("defineConstraints", [])
        self.version_defines = d.get("versionDefines", [])
        self.override = d.get("overrideReferences", False)
        self.precompiled = d.get("precompiledReferences", [])
        self.unsafe = d.get("allowUnsafeCode", False)
        self.sources = []

    @property
    def editor_only(self):
        return self.include == ["Editor"]


def ignored(rel):
    """Unity 가 가져오지 않는 경로(. 으로 시작하거나 ~ 로 끝나는 폴더). Samples~ 는 샘플 검사용으로 첫 단계만 허용한다."""
    parts = rel.split(os.sep)[:-1]
    if parts and parts[0] == "Samples~":
        parts = parts[1:]
    return any(x.startswith(".") or x.endswith("~") for x in parts) or (rel.split(os.sep)[0].endswith("~") and not rel.startswith("Samples~"))


def discover():
    asms = []
    for p in glob.glob(os.path.join(ROOT, "**", "*.asmdef"), recursive=True):
        rel = os.path.relpath(p, ROOT)
        # Unity 가 무시하는 폴더(~ 로 끝나거나 . 으로 시작) 아래는 Samples~ 만 따로 다룬다
        if ignored(rel):
            continue
        asms.append(Asm(p))
    by_dir = sorted(asms, key=lambda a: -len(a.dir))
    for cs in glob.glob(os.path.join(ROOT, "**", "*.cs"), recursive=True):
        rel = os.path.relpath(cs, ROOT)
        if ignored(rel):
            continue
        for a in by_dir:
            if a.dir == ROOT and rel.startswith("Samples~"):
                continue
            if cs.startswith(a.dir + os.sep):
                a.sources.append(cs)
                break
    return {a.name: a for a in asms}


def defines_for(asm, cfg):
    d = set(cfg["defines"]) | set(UNITY_VERSION_DEFINES)
    if cfg["tests"]:
        d.add("UNITY_INCLUDE_TESTS")
    for vd in asm.version_defines:
        pkg = vd["name"]
        if pkg in cfg["packages"] and version_matches(vd.get("expression", ""), PACKAGES[pkg][0]):
            d.add(vd["define"])
    return d


def constraints_ok(asm, defs):
    for c in asm.constraints:
        for alt in c.split("||"):
            alt = alt.strip()
            if (alt.startswith("!") and alt[1:] not in defs) or (not alt.startswith("!") and alt in defs):
                break
        else:
            return False
    return True


def run(cmd, verbose):
    if verbose:
        print("  $ " + " ".join(cmd[:6]) + " ...", flush=True)
    p = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    return p.returncode, p.stdout


ROSLYN = os.environ.get("COCOALIB_ROSLYN", "/home/claude/harness/roslyn/csc.exe")
_REFS_DIR = None


def mcs_base():
    """Roslyn 3.9(C# 9, Unity 6 과 같은 언어 버전) + Unity 의 .NET Standard 2.1 참조 어셈블리."""
    bcl = sorted(glob.glob(os.path.join(_REFS_DIR, "bcl", "*.dll")))
    return (["mono", ROSLYN, "-noconfig", "-nostdlib+", "-langversion:9", "-target:library", "-nologo",
             "-deterministic", "-debug-", "-optimize+",
             "-nowarn:1701,1702,1705,618,649,414,169,67,108,114,162,219,168,8632,8669,436,1591"]
            + ["-r:" + b for b in bcl])


def engine_refs(refs_dir, editor):
    r = sorted(glob.glob(os.path.join(refs_dir, "UnityEngine*.dll")))
    if editor:
        r += sorted(glob.glob(os.path.join(refs_dir, "editor", "UnityEditor*.dll")))
    return r


TP = os.environ.get("COCOALIB_THIRDPARTY", "/home/claude/harness/tp")
# (어셈블리 이름, asmdef 상대 경로 또는 스텁 파일, 추가 정의, 에디터 전용)
# 실제 소스가 있으면 소스로(fetch_thirdparty.sh 참고), 없으면 Harness~/stubs/<이름>.cs 스텁으로 컴파일한다.
THIRDPARTY = [
    ("UniTask", "unitask/src/UniTask/Assets/Plugins/UniTask/Runtime/UniTask.asmdef",
     ["UNITASK_PHYSICS_SUPPORT", "UNITASK_PHYSICS2D_SUPPORT", "UNITASK_PARTICLESYSTEM_SUPPORT",
      "UNITASK_UGUI_SUPPORT", "UNITASK_WEBREQUEST_SUPPORT", "UNITASK_ASSETBUNDLE_SUPPORT"], False),
    # Localization 의 asmref 가 ResourceManager 에 InternalsVisibleTo 를 덧붙인다
    ("Unity.ResourceManager", "addressables/Runtime/ResourceManager/Unity.ResourceManager.asmdef",
     ["src:localization/Runtime/InternalBridge/ResourceManager/AssemblyInfo.cs"], False),
    ("Unity.Addressables", "addressables/Runtime/Unity.Addressables.asmdef", [], False),
    ("UniTask.Addressables", "unitask/src/UniTask/Assets/Plugins/UniTask/Runtime/External/Addressables/UniTask.Addressables.asmdef",
     ["UNITASK_ADDRESSABLE_SUPPORT"], False),
    ("Unity.InternalAPIEngineBridge.013", "localization/Runtime/InternalBridge/Unity.Localization.InternalBridge.asmdef", [], False),
    ("Unity.Localization", "localization/Runtime/Unity.Localization.asmdef",
     ["MODULE_AUDIO", "MODULE_UITK", "PACKAGE_UGUI", "PACKAGE_TMP"], False),
    ("Unity.Localization.Editor", None, [], True),
    ("spine-csharp", "spine/spine-csharp/src/spine-csharp.asmdef", [], False),
    ("spine-unity", "spine/spine-unity/Assets/Spine/Runtime/spine-unity.asmdef", [], False),
    ("DOTween", "dll:dotween/UnityTests.Unity6000.3/Assets/Plugins/Demigiant/DOTween/DOTween.dll", [], False),
    ("PrimeTween.Runtime", "primetween/package/Runtime/PrimeTween.Runtime.asmdef",
     ["UNITY_UGUI_INSTALLED", "AUDIO_MODULE_INSTALLED", "PHYSICS_MODULE_INSTALLED", "PHYSICS2D_MODULE_INSTALLED",
      "UI_ELEMENTS_MODULE_INSTALLED", "TEXT_MESH_PRO_INSTALLED"], False),
    ("Firebase.Messaging", None, [], False),
    ("Unity.Notifications.Android", "notifications/Runtime/Android/Unity.Notifications.Android.asmdef", [], False),
    ("Unity.Notifications.iOS", "notifications/Runtime/iOS/Unity.Notifications.iOS.asmdef", [], False),
    ("MaxSdk.Scripts", "applovin/DemoApp/Assets/MaxSdk/Scripts/MaxSdk.Scripts.asmdef", [], False),
]
TP_BASE_DEFINES = ["UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_ANDROID", "UNITY_2018_3_OR_NEWER", "UNITY_2019_1_OR_NEWER",
                   "UNITY_2019_3_OR_NEWER", "UNITY_2020_1_OR_NEWER", "UNITY_2020_2_OR_NEWER", "UNITY_2021_1_OR_NEWER",
                   "UNITY_2021_2_OR_NEWER", "UNITY_2022_1_OR_NEWER", "UNITY_2022_2_OR_NEWER", "UNITY_2023_1_OR_NEWER",
                   "UNITY_2023_2_OR_NEWER", "UNITY_6000_0_OR_NEWER", "UNITY_2017_1_OR_NEWER", "UNITY_5_3_OR_NEWER",
                   "UNITY_2020_3_OR_NEWER", "UNITY_2021_3_OR_NEWER", "UNITY_2022_3_OR_NEWER", "ENABLE_MONO",
                   "NET_STANDARD_2_1", "NET_STANDARD", "CSHARP_7_3_OR_NEWER", "UNITY_ASSERTIONS"]


def tp_sources(asmdef_path):
    """asmdef 폴더 아래 .cs 중, 다른 asmdef 를 가진 하위 폴더와 Editor/Tests 폴더를 뺀 것."""
    root = os.path.dirname(asmdef_path)
    out = []
    for dirpath, dirnames, filenames in os.walk(root):
        if dirpath != root and glob.glob(os.path.join(dirpath, "*.asmdef")):
            dirnames[:] = []
            continue
        dirnames[:] = [d for d in dirnames if d not in ("Editor", "Tests", "Test") and not d.endswith("~")]
        out += [os.path.join(dirpath, f) for f in filenames if f.endswith(".cs")]
    return sorted(out)


def build_stubs(refs_dir, out, verbose):
    """선택 패키지(제3자) 어셈블리. 실제 소스 → 실제 DLL → 스텁 순으로 찾는다."""
    os.makedirs(out, exist_ok=True)
    built = {}
    for name, spec, extra, editor in THIRDPARTY:
        dll = os.path.join(out, name + ".dll")
        stub = os.path.join(HERE, "stubs", name + ".cs")
        if spec and spec.startswith("dll:") and os.path.exists(os.path.join(TP, spec[4:])):
            built[name] = os.path.join(TP, spec[4:])
            continue
        if spec and not spec.startswith("dll:") and os.path.exists(os.path.join(TP, spec)):
            asmdef = os.path.join(TP, spec)
            d = load_json(asmdef)
            srcs = tp_sources(asmdef)
            refs = engine_refs(refs_dir, editor=True) + sorted(glob.glob(os.path.join(refs_dir, "pkg", "*.dll")))
            refs = [r for r in refs if not os.path.basename(r).startswith("CocoaLib")]
            refs += list(built.values())
            defs = TP_BASE_DEFINES + [x for x in extra if not x.startswith("src:")]
            srcs += [os.path.join(TP, x[4:]) for x in extra if x.startswith("src:") and os.path.exists(os.path.join(TP, x[4:]))]
            unsafe = d.get("allowUnsafeCode", False)
        elif os.path.exists(stub):
            srcs = [stub]
            refs = engine_refs(refs_dir, editor=True) + sorted(glob.glob(os.path.join(refs_dir, "pkg", "Unity*.dll"))) + list(built.values())
            defs, unsafe = [], True
        else:
            continue
        cmd = mcs_base() + ["-out:" + dll, "-nowarn:CS0436,CS1998,CS0414,CS0067,CS0168,CS0219,CS0618,CS0612"] + ["-define:" + x for x in defs]
        if unsafe:
            cmd.append("-unsafe")
        cmd += ["-r:" + r for r in dict.fromkeys(refs)] + srcs
        code, log = run(cmd, verbose)
        if code != 0:
            errs = sorted(set(l for l in log.splitlines() if "error CS" in l))
            print("[제3자 컴파일 실패] " + name + f" ({len(errs)}개 오류)")
            for e in errs[:15]:
                print("    " + e.replace(TP + os.sep, ""))
            continue
        built[name] = dll
    return built


def topo(asms, names):
    seen, order = set(), []

    def visit(n, stack=()):
        if n in seen or n not in names:
            return
        if n in stack:
            raise SystemExit("어셈블리 순환 참조: " + " -> ".join(stack + (n,)))
        for r in asms[n].refs:
            visit(r, stack + (n,))
        seen.add(n)
        order.append(n)

    for n in sorted(names):
        visit(n)
    return order


def build_config(cfg_name, asms, refs_dir, stubs, out_root, verbose, include_samples):
    cfg = CONFIGS[cfg_name]
    out = os.path.join(out_root, cfg_name)
    os.makedirs(out, exist_ok=True)
    pkg_dir = os.path.join(refs_dir, "pkg")
    pkg_asm = {}
    for pkg in cfg["packages"]:
        for an in PACKAGES[pkg][1]:
            p = os.path.join(pkg_dir, an + ".dll")
            if os.path.exists(p):
                pkg_asm[an] = p
            elif an in stubs:
                pkg_asm[an] = stubs[an]
    # Firebase 는 asmdef 가 아니라 자동 참조되는 미리 컴파일된 DLL 이다
    auto_precompiled = [pkg_asm[n] for n in ["Firebase.Messaging", "DOTween"] if n in pkg_asm]

    active = {}
    for name, a in asms.items():
        if a.editor_only and not cfg["editor"]:
            continue
        if name == "HotfixSample" and not include_samples:
            continue
        defs = defines_for(a, cfg)
        if not constraints_ok(a, defs) or not a.sources:
            continue
        active[name] = defs
    # 참조하는 어셈블리가 빠졌으면 Unity 도 그 참조를 무시하고 컴파일한다(없는 참조는 경고)
    built = {}
    failures = []
    skipped = sorted(set(asms) - set(active))
    for name in topo(asms, set(active)):
        a = asms[name]
        defs = active[name]
        if a.editor_only:
            defs = defs | {"UNITY_EDITOR"}
        refs = engine_refs(refs_dir, cfg["editor"] and (a.editor_only or "UNITY_EDITOR" in defs))
        for r in a.refs:
            if r in built:
                refs.append(built[r])
            elif r in pkg_asm:
                refs.append(pkg_asm[r])
        for pre in a.precompiled:
            stem = pre[:-4]
            for cand in [os.path.join(pkg_dir, pre), os.path.join(refs_dir, "editor", pre)]:
                if os.path.exists(cand):
                    refs.append(cand)
                    break
            else:
                if stem in pkg_asm:
                    refs.append(pkg_asm[stem])
        if not a.override:
            refs += auto_precompiled
        # TestRunner 어셈블리는 nunit 을 함께 노출한다
        if any(r in ("UnityEngine.TestRunner", "UnityEditor.TestRunner") for r in a.refs):
            nunit = os.path.join(pkg_dir, "nunit.framework.dll")
            if nunit not in refs:
                refs.append(nunit)
        dll = os.path.join(out, name + ".dll")
        cmd = mcs_base() + ["-out:" + dll] + ["-define:" + d for d in sorted(defs)]
        if a.unsafe:
            cmd.append("-unsafe")
        cmd += ["-r:" + r for r in dict.fromkeys(refs)] + sorted(a.sources)
        code, log = run(cmd, verbose)
        errors = sorted(set(l for l in log.splitlines() if "error CS" in l))
        if code != 0:
            failures.append((name, errors or log.splitlines()[-20:]))
        else:
            built[name] = dll
    return built, failures, skipped


def run_tests(cfg_out, refs_dir, out_root):
    """러너를 (필요하면) 컴파일하고 구성 폴더의 *Tests.dll 을 돌린다. 실패한 어셈블리 수를 돌려준다."""
    runner = os.path.join(out_root, "TestRunner.exe")
    src = os.path.join(HERE, "runner", "TestRunner.cs")
    nunit = os.path.join(refs_dir, "pkg", "nunit.framework.dll")
    if not os.path.exists(runner) or os.path.getmtime(runner) < os.path.getmtime(src):
        code, log = run(["mono", ROSLYN, "-nologo", "-out:" + runner, "-r:" + nunit, src], False)
        if code != 0:
            print(log)
            return 1
    import shutil
    shutil.copy(nunit, os.path.join(out_root, "nunit.framework.dll"))  # 러너 자신이 시작할 때 nunit 을 옆에서 찾는다
    dirs = ";".join([refs_dir, os.path.join(refs_dir, "editor"), os.path.join(refs_dir, "pkg"),
                     os.path.join(refs_dir, "bcl"), os.path.join(out_root, "_stubs")])
    # Cecil 기반 테스트(Hotfix)가 픽스처 옆에서 netstandard 를 찾는다
    for b in glob.glob(os.path.join(refs_dir, "bcl", "*.dll")):
        shutil.copy(b, cfg_out)
    noise = ("mono install", "out of sync", "update one from git", "the other too", "Do not report",
             "probably have a broken", "If you see other", "cant resolve internal call")
    fails = 0
    env = dict(os.environ, LANG="C.UTF-8")
    for dll in sorted(glob.glob(os.path.join(cfg_out, "*Tests.dll"))):
        p = subprocess.run(["mono", runner, dll, "--dirs", dirs], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                           text=True, env=env, timeout=900)
        for line in p.stdout.splitlines():
            if line.strip() and not any(n in line for n in noise):
                print("  " + line)
        if not p.stdout.strip():
            print(f"  ✗ {os.path.basename(dll)}: 러너가 결과 없이 끝났습니다(종료 코드 {p.returncode})")
        if p.returncode != 0:
            fails += 1
    return fails


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--refs", default=os.environ.get("COCOALIB_REFS", "/home/claude/harness/refs"))
    ap.add_argument("--out", default="/tmp/cocoalib-build")
    ap.add_argument("--config", action="append", choices=list(CONFIGS.keys()))
    ap.add_argument("--samples", action="store_true", help="Samples~/Hotfix 도 컴파일")
    ap.add_argument("--test", action="store_true", help="테스트 구성(tests=True)의 *Tests.dll 을 mono 에서 실행")
    ap.add_argument("-v", "--verbose", action="store_true")
    args = ap.parse_args()
    global _REFS_DIR
    _REFS_DIR = args.refs
    if not os.path.exists(os.path.join(args.refs, "UnityEngine.CoreModule.dll")):
        raise SystemExit(f"참조 DLL 이 없습니다: {args.refs} — Harness~/GUIDE.md 6장 '참조 DLL 준비' 를 보세요.")
    if not os.path.exists(ROSLYN):
        raise SystemExit(f"Roslyn 이 없습니다: {ROSLYN} — bash Harness~/setup.sh")
    asms = discover()
    stubs = build_stubs(args.refs, os.path.join(args.out, "_stubs"), args.verbose)
    total_fail = 0
    for cfg in args.config or DEFAULT_CONFIGS:
        built, failures, skipped = build_config(cfg, asms, args.refs, stubs, args.out, args.verbose, args.samples)
        status = "OK" if not failures else "FAIL"
        print(f"[{status}] {cfg}: {len(built)} 어셈블리 컴파일, 제외 {len(skipped)}")
        for name, errs in failures:
            total_fail += 1
            print(f"  ✗ {name}")
            for e in errs[:40]:
                print("    " + e.replace(ROOT + os.sep, ""))
            if len(errs) > 40:
                print(f"    ... 외 {len(errs) - 40}개")
        if args.test and CONFIGS[cfg]["tests"] and not failures:
            total_fail += run_tests(os.path.join(args.out, cfg), args.refs, args.out)
    sys.exit(1 if total_fail else 0)


if __name__ == "__main__":
    main()
