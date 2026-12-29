# CocoaLib 작업 안내 (AI 하네스)

이 폴더(`Harness~/`)는 Unity 가 가져오지 않는다(이름이 `~` 로 끝남). CocoaLib 코드를 고치는 AI 가 **작업을 시작할 때마다 이 문서를 먼저 읽고**, 끝내기 전에 `check.sh` 를 돌린다.

## 0. 매번 할 일

1. 이 문서를 읽는다. 대화가 압축된 뒤에는 전에 읽은 코드를 버리고 파일을 다시 읽은 다음 고친다.
2. 새 코드를 쓰기 전에 **3장 공용 도우미**에 같은 일이 있는지 찾는다. 있으면 그것을 쓰고, 비슷한 코드를 또 만들지 않는다.
3. 고친 뒤 `bash "Harness~/check.sh"` — 7 개 구성이 모두 `[OK]`, 테스트 DLL 마다 `실패 0` 이어야 한다. 고치는 동안은 `check.sh quick`.
4. 공개 API 를 지우거나 바꾸면 CHANGELOG 의 `Removed`(옮길 곳 한 줄)에 적는다.

## 1. 패키지와 버전

- 패키지 `com.cocoa.lib`, Unity 6000.0 이상(사용자 프로젝트는 6000.3.19f1), C# 9, 네임스페이스 루트 `Cocoa.Lib`.
- 저장소: GitHub `Cocoa-Double/Library`. 사용자 PC 의 작업 폴더는 `D:\Hobby\Lib\Assets\Scripts\Library`(Unity 프로젝트 `D:\Hobby\Lib` 안).
- 사용자 프로젝트에 실제로 깔린 패키지: uGUI(TMP 포함), Input System, Physics2D 모듈, Mono.Cecil, HybridCLR 10.0.0, Test Framework. UniTask·Addressables·Localization·Newtonsoft·Spine·DOTween·PrimeTween·Firebase·Mobile Notifications·AppLovin 은 **없다** — 그 모듈은 사용자 Unity 에서 컴파일되지 않으므로 하네스가 유일한 컴파일 검사다.

## 2. 어셈블리 구조

asmdef 가 있는 폴더는 각자 어셈블리, asmdef 가 없는 폴더(`Util/`, `Collection/`, `Event/`, `Data/`, `Interface/`, `UI/`, `Save/`, `Security/`, `Diagnostics/`, `Sound/`, `Tweening/`, `SpriteAnimation/`, `Reddot/` 등)는 루트 `CocoaLib` 어셈블리다.

| 어셈블리 | 폴더 | 조건 |
|---|---|---|
| CocoaLib (코어) | 루트, asmdef 없는 폴더 전부 | 항상. UniTask 가 있으면 `COCOALIB_UNITASK` |
| CocoaLib.Patch / .Hotfix / .Hotfix.HybridCLR | Patch/, Hotfix/, Hotfix/HybridCLR | Patch·Hotfix 항상, HybridCLR 은 `COCOALIB_HYBRIDCLR` |
| CocoaLib.Patch.Addressables, CocoaLib.Addressables | Patch/Addressables, Addressables/ | `COCOALIB_ADDRESSABLES`(+UniTask) |
| CocoaLib.Network, .Ads(.AppLovin), .Push(.Firebase/.MobileNotifications/.Network), .Diagnostics.Network | 같은 이름 폴더 | `COCOALIB_UNITASK` + 각 SDK |
| CocoaLib.Localization(.UI) | Localization/ | `COCOALIB_LOCALIZATION`(+UGUI) |
| CocoaLib.Desktop(.UI), CocoaLib.Reddot.Unity, CocoaLib.SpriteAnimation.UI, CocoaLib.UI.Unity | 같은 이름 폴더 | UI 쪽은 `COCOALIB_UGUI` |
| CocoaLib.Spine, .Tweening.DOTween/.PrimeTween, .Save.Newtonsoft | 같은 이름 폴더 | 각 패키지 정의 기호 |
| CocoaLib.Editor | Editor/(아래 별도 asmdef 제외) | 에디터 |
| CocoaLib.Hotfix.Editor(.Cecil/.HybridCLR), CocoaLib.Localization.Editor | Editor/Hotfix, Editor/Localization/Sync | 에디터 + 각 조건 |
| 테스트 | Tests/Editor (CocoaLib.Editor.Tests, CocoaLib.Hotfix.Editor.Tests, CocoaLib.Addressables.Editor.Tests, HotfixTestFixture) | `UNITY_INCLUDE_TESTS` |

- 선택 어셈블리는 코어를 참조하므로 여러 모듈이 함께 쓸 런타임 코드는 코어(`Util/` 등)에 둔다. 코어에는 선택 어셈블리로 가는 InternalsVisibleTo 가 없어 공용 도우미는 `public` 이다.
- InternalsVisibleTo: 코어·CocoaLib.Editor·Patch·Hotfix·Hotfix.Editor.Cecil·Addressables → 각 테스트 어셈블리.
- Hotfix 에디터 어셈블리는 CocoaLib.Editor 를 참조하지 않는다(Editor/Common 도우미를 못 씀).
- 에디터 코드의 `Cocoa.Lib.Editor.*` 네임스페이스 안에서 `Event.current` 는 `Cocoa.Lib.Event` 네임스페이스로 해석된다 — `UnityEngine.Event.current` 로 쓴다.

## 3. 공용 도우미 (먼저 찾고 쓸 것)

런타임 — 코어, 네임스페이스 `Cocoa.Lib.Util`(컬렉션은 `Cocoa.Lib.Collection`):

| 하고 싶은 일 | 쓸 것 |
|---|---|
| 이벤트를 구독자마다 따로 try/catch 해 부르기 | `SafeEvent.Raise(handlers, args…, "[Tag]", nameof(Event))`. 자주 부르는 이벤트는 add/remove 접근자에서 캐시를 비우고 `SafeEvent.GetCachedInvocationList(handlers, ref cache)` + `Raise(Delegate[] …)`(할당 없음). 콜백 하나는 `SafeEvent.Invoke` |
| 파일 원자적 쓰기·복구 읽기·삭제 | `AtomicFile.WriteAllBytes/WriteAllText`(실패 시 예외), `TryWriteAllBytes/TryWriteAllText`, `ReadAllBytesOrNull/ReadAllTextOrNull`(원본 없이 남은 `.tmp` 복구), `TryDelete`, `TryDeleteDirectory`, `MoveOverwrite`, `Utf8NoBom`, `TempSuffix` |
| 스레드 풀 작업(WebGL 은 그 자리에서) | `BackgroundWork.Run(() => …)` |
| 해시 | `HashUtil.ToHex`, `HexEquals`, `Sha256Hex(byte[]/Stream/string)`, `CreateSha256`, `HmacSha256`, `Fnv1a64/Fnv1a32`(단어·문자열·바이트) |
| DontDestroyOnLoad 호스트 | `PersistentHost.GetOrCreate(ref cached, PersistentHost.NamePrefix + "X")`, OnDestroy 에서 `Release` |
| Task/UniTask 양쪽 분기 | `AsyncCompat.NextFrame/FromResult/IsCompleted/Preserve/Forget` |
| O(1) 등록·해제 + 순회 중 변경 안전 | `IndexedRegistry<T>`(`ForEach` 제자리, `ForEachSnapshot` 사본) |
| 열거형 인덱스 | `EnumIndex<T>`(`SlotCount` 는 internal) |
| 로그 | `Log.Info/Warning/Error/Assert` — 색 인자는 생략(레벨별 기본색). 태그는 `"[Module]"` 상수 |
| 관찰 컬렉션 | `UniObservableCollectionBase<T>`, `SerializedBacking`(내부) |
| 재생 결과·콜백 | `AnimationEndReason`, `PlaybackCallbacks`(SpriteAnimation·Spine 공용) |

Patch 전용(CocoaLib.Patch): `PatchSlotVerifier.GetSignedRecordedEntries`/`ReadVerified`(부팅 때 슬롯 ∩ 서명된 매니페스트, 해시 확인), `PatchJson`(내부), `HotfixNames.ClassifyEntryId`·`LooksLikePe`. Hotfix 에디터: `HotfixCecil`(내부), `HotfixSettings.MenuRoot/LibraryFolder/LibraryPath`. Addressables: `AssetCallbackDispatcher`, `AssetBridgeLedger`(내부).

에디터 — CocoaLib.Editor, `Editor/Common/`, 네임스페이스 `Cocoa.Lib.Editor`:

| 하고 싶은 일 | 쓸 것 |
|---|---|
| JSON 읽기·쓰기 | `EditorJson.Parse`(JsonObject/List/double/string/bool/null, 잘못되면 FormatException), `EditorJson.Serialize(value, pretty)` |
| 코드 생성 | `CodeGenUtility.ToIdentifier/ToPascalIdentifier/EscapeKeyword/MakeUnique/EscapeStringLiteral/EscapeXmlDoc/WriteIfChanged`(바뀐 파일만 씀) |
| 에셋 폴더·경로 | `EditorAssetPaths.EnsureFolder/Normalize/Resolve/GetParent/IsUnderAssets` |
| "문자열 + 이름 목록 팝업" 드로어 | `StringPickerDrawer<TSource>` 상속 |
| 스프라이트 굽기 | `Editor/SpriteAnimation/Baking/`: `AtlasPacker`, `PixelOps`, `SubAssetSpriteWriter`, `GeneratedPages`, `TextureImporterEdit`, `BakeRunner`, `BakeProgress`, `SpriteBakeException`, `ProjectAssetCache<T>`, `DerivedAssetOwnership` |

## 4. 규칙

- **동작 보존**: 리팩터에서 동작을 바꾸면 버그 수정으로 CHANGELOG `Fixed` 에 적는다.
- **보안 코드**(매니페스트 서명·검증, 슬롯·해시 대조, 부팅 가드, 패치 재작성기의 금지 호출, IsSafeId)는 검사를 하나도 빼지 않는다.
- **저장 키·직렬화 이름을 바꾸지 않는다**: PlayerPrefs/EditorPrefs/SessionState 키, 파일 이름, JSON 필드 이름, `[SerializeField]` 필드 이름(바꿔야 하면 `FormerlySerializedAs`). 저장 바이트가 바뀌는 변경(예: Newtonsoft 설정)도 피한다.
- **.meta**: 새 `.cs` 옆에 두 줄짜리 `.meta`(끝 줄바꿈 없음) — `fileFormatVersion: 2` / `guid: <32자리 소문자 16진수>`. 새 폴더는 `Util/Log.meta` 형식. 지우면 .meta 도 지운다. 기존 guid 는 바꾸지 않는다.
- **C# 9 만**: `global using`, 파일 범위 네임스페이스, `record`·`init` 쓰지 않음(IsExternalInit 없음).
- **선택 패키지 코드는 정의 기호 안과 자기 asmdef 안에.** 다른 어셈블리 타입을 쓰기 전에 asmdef 참조를 확인한다.
- **스타일**: Allman 중괄호, 명시적 타입, `_camelCase` private 필드, 기존 파일처럼 `#region`, 한국어 주석(`//==`, `/// <summary>`, `~니다`). 코드를 그대로 다시 말하는 주석은 달지 않는다.
- **큰 파일**: 800 줄을 넘기면 역할별 `partial` 파일로 나눈다(`Foo.Bar.cs`).
- 회사 코드(wpc 등)를 옮길 때는 일반화해 다시 쓰고, 회사 SDK 키·광고 단위 ID 는 복사하지 않는다.

## 5. 검증 하네스

```
bash "Harness~/check.sh"          # 전체: 7 구성 컴파일 + 테스트 (약 6분)
bash "Harness~/check.sh" quick    # device-editor 컴파일 + 테스트 (약 2분)
python3 "Harness~/build.py" --config full-editor --test    # 구성 하나
```

| 구성 | 뜻 |
|---|---|
| device-editor | 사용자 프로젝트와 같은 패키지 구성의 Windows 에디터 (+테스트) |
| full-editor | 선택 패키지 전부의 에디터 (+테스트) |
| full-android-il2cpp | 패키지 전부 + Android IL2CPP 플레이어 |
| min-ios-il2cpp | 선택 패키지 없음 + iOS IL2CPP 개발 빌드 |
| notask-editor / notask-android-il2cpp | UniTask 만 뺀 구성 — `#else`(Task) 분기 컴파일 |
| full-win-mono | 패키지 전부 + Windows Mono 플레이어(데스크톱 펫) |

- 컴파일: asmdef 의 references·defineConstraints·versionDefines·includePlatforms·overrideReferences·precompiledReferences 를 Unity 처럼 해석해 Roslyn 3.9(`-langversion:9`)로 의존 순서대로 컴파일한다. 참조는 사용자 PC 의 실제 Unity 6000.3 DLL(엔진 모듈, UnityEditor, .NET Standard 2.1, ScriptAssemblies, PackageCache)이다.
- 선택 패키지: `fetch_thirdparty.sh` 가 받은 실제 소스(UniTask, Addressables 2.11.2, Localization 1.5.14, Spine 4.3, PrimeTween, Mobile Notifications, AppLovin MAX, DOTween DLL)를 먼저 컴파일한다. Firebase Messaging 과 Localization Editor 는 `stubs/` 의 시그니처 스텁이다.
- 테스트: Unity 내장 nunit(3.5)의 러너 API 로 mono 에서 돈다(`runner/TestRunner.cs`). 엔진 네이티브 호출(JsonUtility, Debug.Log, AssetDatabase, ScriptableObject 등)이 필요한 테스트는 "Unity 필요" 로 따로 센다 — **판정 안 됨**이지 통과가 아니다. 그 수가 이유 없이 늘면 안 된다. 순수 로직은 네이티브 호출 없이 테스트할 수 있게 짠다(예: `SafeEvent.ErrorSink`).
- 하네스가 못 보는 것: 실제 Unity 에서의 동작(에셋 굽기, 직렬화 왕복, 인스펙터, IL2CPP 빌드, 기기). 이런 변경은 사용자에게 Unity 에서 확인할 항목을 알려준다.

## 6. 클라우드 세션에서 하네스 준비

1. `bash "Harness~/setup.sh"` — mono-devel, Roslyn 3.9(github mono/roslyn-binaries), 선택 패키지 소스를 `/home/claude/harness/` 아래에 준비한다. (NuGet·Unity 레지스트리·openupm 은 막혀 있다. mcs 는 C# 8/9 를 못 읽어 쓰지 않는다.)
2. **참조 DLL 준비** — 사용자 PC 에서 기기 도구(device_stage_files, 읽기 전용 폴더 접근 요청)로 가져와 `/home/claude/harness/refs/` 에 둔다:
   - `refs/` ← `C:\Program Files\Unity\Hub\Editor\6000.3.19f1\Editor\Data\Managed\UnityEngine\UnityEngine*.dll`(엔진 모듈 전부)
   - `refs/editor/` ← `...\Managed\UnityEditor.dll`, `...\Managed\Newtonsoft.Json.dll`, `...\Managed\UnityEngine\UnityEditor.CoreModule.dll`, `UnityEditor.UIElementsModule.dll`, `...\Data\NetStandard\EditorExtensions\Microsoft.CSharp.dll`
   - `refs/bcl/` ← `...\Data\NetStandard\ref\2.1.0\netstandard.dll`, `...\NetStandard\compat\2.1.0\shims\netfx\*.dll`, `...\shims\netstandard\` 의 System.Runtime·Memory·Threading.Tasks.Extensions·Collections·Runtime.InteropServices·ValueTuple
   - `refs/pkg/` ← `D:\Hobby\Lib\Library\ScriptAssemblies\` 의 UnityEngine.UI, UnityEditor.UI, Unity.TextMeshPro(.Editor), UnityEngine/UnityEditor.TestRunner, HybridCLR.Runtime/Editor, Unity.InputSystem, Unity.Timeline, Unity.Burst, Unity.Collections, Unity.Mathematics, 그리고 `D:\Hobby\Lib\Library\PackageCache\com.unity.ext.nunit@*\net40\unity-custom\nunit.framework.dll`, `com.unity.nuget.mono-cecil@*\Mono.Cecil.dll`
   - Unity 버전을 올리면 다시 가져온다.
3. 작업 사본은 저장소를 클론해 쓴다(`git clone https://github.com/Cocoa-Double/Library`). 출력은 `/tmp/cocoalib-build-<폴더 이름>` 이라 사본 여러 개를 함께 돌려도 겹치지 않는다.

## 7. 사용자에게 넘기기

- 커밋 메시지: Conventional Commits, 제목 `type(scope): 설명` 58 자 이하, 본문 1~3 문장 뒤 `- ` 항목, `~다` 체, 줄을 일정 폭에서 끊지 않음, 트레일러 없음. **커밋까지만**, push 는 사용자가 한다.
- 커밋은 PowerShell 스크립트로 넘긴다: `.commits\<날짜>-<이름>.ps1`(UTF-8 BOM + CRLF, `New-Commit`, `-DryRun`, `$RecentTitles` 로 중복 방지, 커밋별 문서 판본은 `.commits\<이름>\<n>\`). 답변에 커밋 메시지·파일 목록·전체 경로 실행 명령을 보인다.
- 사용자 PC 의 줄 끝: `.cs`·`.meta` 는 CRLF, asmdef·json·md 는 LF, BOM 없음. 예외: `Editor/CocoaLib.Editor.asmdef` 는 CRLF, `Event/EventBus.cs`·`Tweening/DOTween/DOTweenHandler.cs`·`Util/Singleton/Singleton.cs` 는 LF. 저장소(git)는 LF.
- 사용자 PC 에 쓸 때(`device_commit_files`): 덮어쓰기 전에 그 파일을 가져와 저장소 HEAD 와 같은지(`--strip-trailing-cr`) 확인하고 `expectedMtimeMs` 를 넘긴다. 한 번에 50 개까지. 파일 삭제는 커밋 스크립트의 Remove-Item 으로.
- 코드는 스니펫이 아니라 파일 전체로 보여준다.
