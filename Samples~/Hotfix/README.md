# Hotfix 샘플 — 버그 → 패치 → 서명 → 게시 → 다음 실행에서 고쳐짐

`BattleMath.ApplyDamage` 에 일부러 넣은 버그(피해를 더함)를 출시 뒤 코드 패치로 고칩니다. Mono 스크립팅 백엔드(에디터, Windows·macOS·Android Mono 빌드)와 IL2CPP + HybridCLR(아래 "IL2CPP 빌드에서 시험")에서 동작합니다. HybridCLR 가 없는 IL2CPP 빌드는 원본 코드로 동작합니다.

## 준비

1. `Cocoa > Lib > Hotfix > Mono.Cecil 설치` (com.unity.nuget.mono-cecil). 스크립트가 다시 컴파일될 때까지 기다립니다.
2. `Project Settings > Cocoa Lib > Hotfix` 에서 `핫픽스 주입 사용` 을 켭니다. 이 샘플은 `[Hotfixable]` 을 붙인 함수만 쓰므로 자동 주입은 필요 없습니다.
3. `Cocoa > Lib > Hotfix > 서명 키 > 개발용 키 만들기 (dev-)` → `개발용 공개키를 Trust Store 에 넣기`. `Assets/Resources/CocoaPatchTrustStore.asset` 이 생깁니다(부팅 때 서명을 다시 확인하는 데 씀).

## 빌드에서 시험 (Development Build, Mono)

1. 빈 씬에 `HotfixSampleView` 를 붙이고 Mono 백엔드 + Development Build 로 빌드합니다. 콘솔에 `빌드 {ID}: 함수 2 개에 주입했습니다` 가 나오고 `HotfixBuilds/{ID}/` 가 생깁니다.
2. 빌드를 실행해 `10 피해 주기` 를 누르면 HP 가 오릅니다(버그).
3. `PatchTemplates~/HeroFix.cs` 를 프로젝트 루트의 `HotfixPatches/` 에 복사합니다(폴더가 없으면 만듦).
4. `Cocoa > Lib > Hotfix > 패치 빌드 (기준 빌드 선택)` → `HotfixBuilds/{ID}` 를 고릅니다. `HotfixBuilds/{ID}/patch/` 에 `CocoaHotfixPatch.dll` 과 `publish.json` 이 생깁니다.
5. `Cocoa > Lib > Hotfix > 게시 명세로 폴더에 게시 (dev 키)` → 4 번의 `publish.json` → 출력 폴더로 `HotfixSampleView` 가 읽는 기본 경로(`Application.dataPath` 의 상위 폴더 아래 `PatchServer/live`)를 고릅니다.
   - Windows·Linux: 실행 파일 옆(`{빌드}_Data` 의 상위 폴더)의 `PatchServer/live`.
   - macOS: `Application.dataPath` 가 `{빌드}.app/Contents` 라 기본 경로가 `.app` 번들 안(`{빌드}.app/PatchServer/live`)입니다. 번들 안에 쓰기 싫으면 `Base Url` 에 다른 폴더나 http 주소를 넣으세요.
   - Android(Mono): 앱 데이터가 APK 안이라 읽기 전용이고 폴더로 넣을 수 없습니다. `PatchServer` 폴더에서 정적 서버를 띄우고(예: `python -m http.server 8000`) `Base Url` 에 `http://{PC 주소}:8000/live/` 를 넣으세요. http 는 Player Settings > Other Settings > `Allow downloads over HTTP` 를 `Allowed in development builds` 로 바꿔야 받습니다.
   - 게시 명세(`publish.json`)는 채널 전체의 스냅숏입니다. 패치 빌드는 그 자리의 이전 `publish.json` 에서 code 항목만 바꾸고 나머지는 그대로 두므로, 실제 게임에서는 지금 게시 중인 명세(config·table·catalog 항목, 인라인 설정, 킬 스위치, appId)를 합쳐 둔 뒤 게시하세요. 빠진 항목·설정은 게시하는 순간 철회됩니다. sequence 는 0 이면 출력 폴더의 기존 게시본 + 1 이고(개발용 메뉴는 처음 게시하는 폴더면 1), 출시용 CLI 는 기존 게시본이 없는 폴더면 sequence 를 명세에 직접 적어야 합니다. appId 를 비우면 개발용 메뉴가 이 프로젝트의 `Application.identifier` 를 넣습니다.
6. 실행 중인 빌드에서 `패치 확인·받기` → "앱을 다시 켜면 적용됩니다". 다시 켜면 `부팅 결과: Applied (슬롯 2 개)` 이고 HP 가 줄어듭니다.

## IL2CPP 빌드에서 시험 (HybridCLR, Android·iOS)

1. `Cocoa > Lib > Hotfix > HybridCLR 설치 (IL2CPP 핫픽스)` → 설치가 끝나면 열리는 `HybridCLR/Installer...` 창에서 Install. 스크립팅 백엔드를 IL2CPP 로 둡니다(HybridCLR 설정의 핫업데이트 어셈블리 목록은 비워 둠).
2. Build Settings(Build Profiles)에서 대상(Android·iOS)과 **Development Build 를 먼저 켭니다.** Generate/All 은 지금 빌드 설정으로 임시 빌드를 하므로 출시 빌드와 설정이 같아야 합니다.
3. 빌드 직전에 `Cocoa > Lib > Hotfix > HybridCLR 빌드 준비 (Generate/All)` 를 실행합니다(임시 빌드라 몇 분 걸림). 끝나면 콘솔에 `HybridCLR 빌드 준비(Generate/All)를 마쳤습니다` 가 나옵니다. 그 뒤 코드·설정을 바꾸지 말고 바로 Development Build 로 빌드합니다(바꾸면 출시 빌드가 브리지 검사에서 멈추니 다시 실행). 콘솔에 주입 로그와 `보충 메타데이터용 AOT DLL N 개를 기준 빌드에 보관했습니다` 가 나옵니다.
4. 위 "빌드에서 시험" 의 3~6 번과 같습니다. 패치가 AOT 에 없는 제네릭을 쓰면 `patch/aotmeta/` 와 publish.json 의 `aotmeta.*` 항목이 함께 생깁니다(이 샘플의 HeroFix 는 쓰지 않음). 게시 폴더는 기기에서 읽을 수 없으므로 http 서버의 `Base Url` 을 쓰세요.
5. 다시 켜면 `부팅 결과: Applied (슬롯 2 개)` 이고 실행기 이름은 `HybridCLR` 입니다.

## 에디터에서 빠르게 시험 (서명 없음)

1. 설정에서 `에디터에서도 주입(실험적)` 을 켜고 아무 스크립트나 다시 컴파일되게 합니다(콘솔에 `에디터 주입: HotfixSample 함수 2 개`).
2. `HeroFix.cs` 를 `HotfixPatches/` 에 둔 채 `Cocoa > Lib > Hotfix > 에디터에서 패치 시험 (서명 없음)` → Play 모드로 들어가며 바로 적용됩니다(`AppliedUnsignedInEditor`).
3. `에디터 패치 시험 끄기` 로 원래 흐름으로 돌아갑니다.

## 확인할 것

- 패치를 적용한 실행이 안정되기 전(기본 30 초)에 3 번 연달아 비정상 종료하면 다음 실행에서 그 패치를 끄고 코드 슬롯을 비워 원본 코드(버그가 있는 원래 동작)로 돌아갑니다(`RolledBack`). 이전 패치로 되돌리지 않으며, 꺼진 패치는 같은 내용으로 다시 받지 않습니다. 고친 패치를 새로 게시하면 다음 확인에서 받습니다.
- 게시 폴더의 `CocoaHotfixPatch.dll` 을 고치면 해시가 맞지 않아 받지 않고, 캐시의 DLL 을 고치면 부팅 때 `VerifyFailed` 로 올리지 않습니다.
- 다른 빌드(빌드 ID 가 다른 실행 파일)는 이 패치를 받지 않습니다.
