# Changelog

## [0.13.0] - 2026-12-29

### Added
- Desktop: `DesktopWindow.LayoutCompleted` 이벤트와 `IsLayoutReady`. 창 배치 루틴이 크기·위치 적용, 스타일 재적용, Overlay 기억 대상 복원, 클릭 통과 재판정까지 마친 뒤 알린다(처음 적용, 모니터 배치 변경, 설정 변경 모두). 끝나기 전에 새 배치가 시작되면 마지막 배치만 알리고, 배치를 시작하지 않는 경우(적용 전, 호스트 없음)는 알리지 않는다. 에디터 모의와 다른 플랫폼에서도 같은 시점에 오며, 구독자 예외는 로그로 남기고 흐름을 끊지 않는다.
- Patch: 원격 패치 코어 `CocoaLib.Patch`(네임스페이스 `Cocoa.Lib.Patch`). 정적 서버에 올린 매니페스트(`patch-manifest.json`)와 별도 서명 파일(`.sig`)을 받아 서명 → 스키마·채널·appId → 만료 → sequence → appVersion·buildId → 항목 형식 → 파일별 크기·SHA-256 순서로 검증하고(`PatchManifestValidator`, 실패는 `PatchStatus`), 종류별 handler 로 적용한다(`PatchClient.CheckAsync`/`ApplyAsync`, UniTask 가 있으면 UniTask 아니면 Task).
  - 서명: RSA 3072 비트 이상, PKCS#1 v1.5 + SHA-256(`RsaSignatureVerifier`, `ISignatureVerifier`, `RSA.Create() ?? new RSACryptoServiceProvider()`). keyId 별 공개키 여러 개(`PatchKeyRing`, `PatchTrustStore` 에셋을 Resources/CocoaPatchTrustStore 에 두면 자동). 릴리스 빌드는 `dev-` 키 서명을 거부하고, 서명 확인 끄기는 `UNITY_EDITOR` 에서만 있다. 원격 키 교체는 없다.
  - sequence 는 채널별로 디스크(state.json)에 남겨 옛 매니페스트 재전송을 막는다. 작으면 거부하고, 같은 값은 그 채널에서 마지막으로 받아들인 매니페스트의 SHA-256(채널별로 state 에 기록)과 같을 때만 받는다(같은 번호로 다른 내용이 서명돼도 되돌아가지 않음, 해시 기록이 없으면 — 이전 형식의 state — 받음). 만료 시각이 없으면 거부한다. 서명이 맞기 전에는 keyId 만 읽는다.
  - 캐시 슬롯 `PatchCacheSlots`: `persistentDataPath/cocoalib-patch/{kind}/` 의 staging → active → previous. 항목 파일은 `{kind}/blobs/{sha256}` 에 한 번만 두고 슬롯에는 기록·매니페스트·서명만 둔다(바뀌지 않은 파일은 복사하지 않음, 쓰지 않는 blob 은 정리). 검증 뒤 폴더 이름 바꾸기로 올리고, 실패하면 previous 로 되돌린다. 올리는 도중 꺼지면 다음에 마저 올리거나 되돌린다. 파일 쓰기는 임시 파일 + 디스크 내림 + File.Replace/Move(`AtomicFile`), 읽기는 남은 임시 파일을 쓰지 않는다.
  - 크기 상한: 매니페스트 256KB, 서명 4KB(받기 상한과 캐시 묶음 파일이 같은 `PatchFiles.MaxSignatureBytes`, 옵션은 이보다 크게 둘 수 없음), 항목 64MB 와 handler 별 상한(`IPatchHandler.CheckEntry`). 항목은 매니페스트의 size 를 상한으로 받고 Content-Length 를 먼저 보며(`IPatchTransport.FetchAsync(url, maxBytes, …)`), 넘으면 `PatchStatus.TooLarge`. 큰 파일 해시는 스레드 풀에서 계산하고(WebGL 은 그 자리에서, `BackgroundWork.Run`), 받은 바이트를 handler 에 그대로 넘긴다(`PatchStageContext.ReadEntry`).
  - 부팅 재검증 `PatchBootOptions`(채널, 공개키, 만료 유예 기본 30 일, 캐시 루트, AppId, AppVersion — 기본 `Application.version`)와 `PatchSlotVerifier`: 슬롯에 함께 남긴 매니페스트 원본·서명을 다시 확인하고 확인 때와 같은 비교(시각은 같은 `PatchManifestValidator.NormalizeUtc`)로 채널·appId·appVersion(앱을 업데이트하면 옛 버전용 슬롯·인라인 설정을 올리지 않음)·buildId·만료+유예·sequence(종류별 슬롯 하한 — Commit·Restamp 때만 올라가는 state.json `slotFloors` — 이상. 확인만 하고 적용하지 못하거나 다운로드가 실패해도 기존 슬롯 유지)를 보고, 항목마다 minAppVersion·buildId 규칙을 다시 적용해 맞지 않는 항목은 빼고, 그 매니페스트의 해시로 파일을 대조한다(`PatchManifestValidator.VerifyStored`). 바뀌지 않은 슬롯도 확인할 때마다 매니페스트를 최신으로 바꾼다.
  - 킬 스위치 `PatchKillSwitch`: 로컬 켬 AND 원격에서 끄지 않음(원격은 끄기만), 코드 핫픽스·데이터 패치·기능 이름 단위. 부팅 때 부팅 채널의 값만 — state.json 의 채널별 값과 서명을 다시 확인한 그 채널의 마지막 매니페스트(`latest-{채널}.pack`, state 보다 먼저 씀)의 값을 — 합쳐(끄기 우선) 오프라인에서도 걸린다(끄기 해제도 새 매니페스트를 받아야 반영).
  - 원격 설정 `RemoteConfig`: config 파일 층 → 매니페스트 인라인 → 내장 기본값 순서, InvariantCulture 숫자. 서명 없는 파일에 남기지 않고 부팅 때 서명된 마지막 매니페스트와 검증된 config 슬롯에서 다시 만든다. 조회는 불변 스냅숏(잠금·할당 없음)이고 같은 내용이면 Changed 를 내지 않는다. 인라인 설정과 킬 스위치는 Check 단계에서 바로 반영한다.
  - 항목 id·kind 는 안전한 이름만, sha256 은 16 진수 64 자만(blob 이름), 크기가 다른 blob 은 다시 받고 부팅 검증에 실패한 blob 은 지움, 원본 없이 남은 .tmp 는 읽을 때 복구, 캐시 예약 이름(slot.json, manifest.*, staging, active, previous, blobs, state.json, latest.*, latest-*, *.tmp)과 같은 (kind, id) 중복은 거부. code 항목은 buildId 필수. 받아들인 것보다 옛 계획의 Apply 는 `OldSequence`, 코드 철회는 킬 스위치와 상관없이 처리한다.
  - 전송 `IPatchTransport`(바이트): `UnityWebRequestPatchTransport`(https 아님 경고), `FolderPatchTransport`. Network 모듈의 문자열 본문·UniTask 필수 전송과 분리했다.
  - handler 계약 `IPatchHandler`(Stage → CommitAsync → Revert, `PatchTiming` Runtime/Boot)와 종류별 독립 롤백.
  - 에디터: 서명 엔진 `PatchSigner`(`CocoaLib.Hotfix.Editor`, UnityEditor API 를 쓰지 않음) — RSA 3072 키 만들기(개인키 파일은 Unix 에서 600), 매니페스트 서명, 폴더 게시(파일 먼저, 매니페스트 마지막), 게시 명세(publish.json — 채널 전체 스냅숏, appId 필수, sequence 0 이면 출력 폴더의 게시본 + 1 이고 게시본이 없는 폴더면 직접 적어야 하며 게시본보다 크지 않으면 거부, 만료 90 일 초과 경고·365 일 초과 거부, 개발용 기본값 `ApplyDevDefaults`). 개인키는 ~/.cocoalib/keys 또는 환경변수 `COCOALIB_PATCH_KEY`(`COCOALIB_PATCH_KEY_ID` 가 요청 keyId 와 같을 때만, dev- 요청에는 안 씀). code 항목 .dll 은 등록된 검사기(`PatchSigner.CodeEntryValidator(바이트, buildId)`)를 통과해야 서명한다. 릴리스 빌드의 Trust Store 는 dev- 공개키를 등록하지 않는다.
  - 앱 식별자: 매니페스트 필수 필드 `appId` 와 `PatchClientOptions.AppId`·`PatchBootOptions.AppId`(기본 `PatchBootOptions.PlatformDefaultAppId` — `Application.identifier`, 그 값이 비는 Windows·Linux 플레이어와 그 대상을 고른 에디터에서는 "회사 이름.제품 이름". 게시 도구의 개발용 기본값과 패치 빌더의 새 명세도 같은 값)가 같아야 받아들인다(`PatchStatus.AppIdMismatch`). 같은 키·채널을 쓰는 다른 앱의 매니페스트 재사용을 막는다. 플랫폼마다 식별자가 다르면 공용 AppId 를 정해 두 옵션에 같은 값을 넣거나(부팅 쪽은 `AfterAssembliesLoaded` 시점) 플랫폼별 채널을 쓴다. 쓰는 AppId 가 비면 한 번 경고한다.
  - 매니페스트와 서명은 한 파일(`manifest.pack`, `latest-{채널}.pack` — `PatchFiles.Pack`/`TryUnpack`)로 한 번에 바꿔, 사이에 꺼져도 짝이 어긋나 서명 확인이 실패하지 않는다.
  - 전송: `PatchClientOptions.StallTimeoutSeconds`(기본 30)는 받은 바이트가 그 시간 동안 늘지 않으면 멈추는 정체 시간이다(요청 전체 시간 제한이 아니라 느린 회선의 큰 파일도 받음, 앱이 멈춰 있던 시간 — 1 초 넘는 프레임 간격 — 은 세지 않음). http 금지 설정(`Allow downloads over HTTP = Not allowed`)에서 요청이 시작부터 예외를 던지면 정리하고 실패 결과(설정 안내)로 돌려주며, PatchClient 는 전송 예외를 `DownloadFailed` 로 바꾸고 그 종류의 staging 을 버린다.
  - 적용: 바뀌지 않은 항목의 blob 도 다시 올릴 때 크기·해시를 확인하고(틀리면 지워 다음에 다시 받음, 읽기 자체가 실패하면 지우지 않고 `DownloadFailed` 로 두되 다음 확인에서 그 항목을 다시 받음) 확인한 바이트를 handler 에 넘긴다. Stage 뒤 슬롯을 올리지 못하면 handler.Revert 를 불러 Stage 가 만든 것을 정리한다. 같은 캐시 루트의 PatchClient 가 여럿이면 루트 단위로 잠가 겹치면 `Canceled` 이고, 잠근 직후 state·슬롯 기록을 디스크에서 다시 읽어 다른 클라이언트가 올린 값을 덮어쓰지 않는다.
  - `RemoteConfig`·`PatchKeyRing.Default`·`PatchFiles.DefaultRoot` 는 처음 읽기에 실패해도(메인 스레드 밖 등) 실패를 저장하지 않고 다음에 다시 읽는다. 키링을 아직 읽지 못했으면 원격 설정·킬 스위치의 부팅 값도 저장하지 않는다. DefaultRoot 와 `Application.identifier`·`version` 은 메인 스레드에서 처음 읽은 값을 저장한다(SubsystemRegistration 에서 비운 뒤 미리 읽음 — 도메인 리로드 없는 Play 에서도 새 값).
- Patch: 데이터 handler. `RemoteConfigPatchHandler`(kind=config, 파일 층으로 반영·되돌리기), `MasterTablePatchHandler`(kind=table, 기존 에셋을 고치지 않고 같은 타입의 새 인스턴스에 JSON 을 덮어써 콜백으로 넘김, 빈 테이블 거부, 항목이 빠지면 내장 테이블, 부팅 때 `ApplyActive`), `AddressablesCatalogPatchHandler`(kind=catalog, `CocoaLib.Patch.Addressables`, com.unity.addressables 1.19 이상일 때만, 새 카탈로그가 성공한 뒤 이전 것을 뺌, 부팅 때 `LoadActiveAsync` — 기존 locator 순서를 바꾸지 않아 같은 주소 덮어쓰기는 지원하지 않음). handler 별 크기 상한(설정 1MB, 테이블 16MB, 카탈로그 32MB), 부팅 재적용은 서명·해시 재검증을 거치고, 교체된 테이블 인스턴스는 내장 에셋을 빼고 Destroy(Edit 모드에서는 DestroyImmediate)한다. 등록하지 않은 테이블 id 는 받지 않고 건너뛰어(NoHandler) 그 항목 하나로 table 종류 전체가 실패하지 않으며, 이미 active 에 있던 그 id 는 철회로 보지 않고 기록을 그대로 둔다. Stage 뒤 Commit 전에 되돌리면 넘기지 못한 새 테이블 인스턴스를 파괴한다.
- Samples~/Patch: 로컬 폴더에 dev 키로 게시한 매니페스트로 원격 설정을 바꾸고 킬 스위치로 기능을 끄는 샘플(`PatchSampleView`, 메뉴 `Cocoa > Lib > Samples > Patch > 로컬 서버 폴더에 게시 (dev 키)`). package.json 에 samples 항목을 더했다. 샘플 게시 메뉴는 명세의 appId 가 비면 프로젝트의 `Application.identifier` 를, 처음 게시하는 폴더면 sequence 1 을 채운다.
- Hotfix: 코드 핫픽스 런타임 `CocoaLib.Hotfix`(네임스페이스 `Cocoa.Lib.Hotfix`). `[Hotfixable]`(메서드·프로퍼티·타입·어셈블리), `[NoHotfix]`, `[HotfixPatch(typeof(X), nameof(X.Foo))]`, 실행기 계약 `IHotfixAssemblyLoader`(`MonoHotfixAssemblyLoader` — `ENABLE_MONO || UNITY_EDITOR`, IL2CPP 는 `NullHotfixAssemblyLoader`), `HotfixPatchHandler`(kind=code, 다음 실행부터).
  - 부팅 적용 `HotfixRuntime`: BeforeSceneLoad 메인 스레드 1 회. 주입된 어셈블리의 빌드 ID 를 `PatchBuildInfo.CodeBuildId` 에 넣고, 킬 스위치·자동 적용 확인 → 저장된 매니페스트 서명 재확인과 DLL SHA-256 대조 → `Assembly.Load(dll, pdb)` → `CocoaHotfixPatchEntry.Apply()`(리플렉션은 진입점 찾기 한 번). 결과 `HotfixBootStatus`.
  - 크래시 롤백 `HotfixBootGuard`: SessionMarker 와 같은 실행 중 표시 방식(원자적 쓰기, 같은 내용이면 쓰지 않음). 같은 패치로 안정(30 초 또는 정상 종료) 전에 끝난 실행이 `CrashThreshold`(3) 번이면 그 패치를 끄고 코드 슬롯을 비워 원본 코드로 돌아간다(이전 슬롯은 부팅 하한보다 옛것이라 쓰지 않음, 꺼진 목록은 유지). 에디터에서는 Play 를 끝낼 때 가드 드라이버를 DestroyImmediate 한다. 이미 꺼진 패치도 같은 경로, 꺼진 패치의 sha256 은 다시 받지 않는다. 백그라운드 전환은 세지 않는다. 코드 슬롯이 비면 서명 확인 없이 바로 끝나고, PDB 는 에디터·Development Build 에서만 읽는다.
  - 에디터에서 도메인 리로드 없이 Play 해도 지난 Play 의 슬롯 값이 남지 않게 부팅 때 비운다(`HotfixRegistry.ClearSlots`).
- Hotfix: Mono.Cecil IL 주입기 `CocoaLib.Hotfix.Editor.Cecil`(com.unity.nuget.mono-cecil 이 있을 때만, `COCOALIB_CECIL`). 대상 메서드 시작에 `ldsfld 슬롯; dup; brfalse.s POP; …; callvirt Invoke; ret; POP: pop` 분기를 넣고 본문을 짧은 형식으로 맞춘다(패치가 없을 때 할당 0, 인자 두 개 정적 메서드 +17 바이트). 슬롯은 어셈블리마다 `__HotfixSlots`(정적 생성자 없음)의 델리게이트 필드이며 Func/Action 을 다시 쓰거나 시그니처별 `Sig_N`(인자 17 개 이상, 구조체 ref this, ref/out/in, ref struct)을 만든다. 정적·인스턴스·구조체 인스턴스·프로퍼티 접근자·ref/out/in, async·IEnumerator 시작 메서드를 지원한다.
  - 대상 선정(`HotfixTargetSelector`): 기본 `[Hotfixable]` 만(Explicit), 설정 `AutoInjectAll` 이면 `[assembly: Hotfixable]` 어셈블리 전체 − `[NoHotfix]`. 하드 거부(Security·Ads, Patch·Hotfix 기반 코드, Unity·System, 결제·인증 이름 목록)는 속성으로도 못 켜고 Save·Network 는 기본 제외. 생성자·제네릭·컴파일러 생성·abstract·extern·인터페이스·BurstCompile·포인터·stackalloc·가변 인자·ref 반환은 자동 제외하고 이유를 남긴다. 금지 이름은 주입 쪽에서 네임스페이스를 포함한 타입 전체 이름과 메서드 이름을 본다. 자동 주입에서는 자동 프로퍼티 접근자와 IL 16 바이트(`MinMethodIlBytes`) 이하 메서드도 뺀다(직접 `[Hotfixable]` 은 유지).
  - 접근 통로: 주입한 타입마다 안쪽 `__HotfixAccess`(internal)에 통로를 만들고(private 중첩 타입은 바깥 타입이 전달), 대상 어셈블리에 `[InternalsVisibleTo("CocoaHotfixPatch")]` 를 넣는다. 범위 `HotfixAccessorScope`(Auto 기본 — 필드는 주입한 타입마다, 메서드·생성자는 `[Hotfixable]` 타입만 / None / Fields / FieldsAndMethods). 필드는 ref(`F_`), readonly 필드는 값 getter(`R_`), 모두 AggressiveInlining. `[NoHotfix]`(필드에도 붙일 수 있게 함)·금지 이름·하드 거부 멤버는 통로를 만들지 않는다. 원본 복사본 `Foo__orig` 는 선택(기본 끔, `[Preserve]`).
  - 빌드 ID: 어셈블리마다 SHA-256(이름, 주입 후 내용 해시, 플레이어 지문) 앞 32 자를 `__HotfixSlots.BuildId` 와 `GetBuildId()` 로 넣는다. 지문은 Unity 버전·백엔드·플랫폼·Development 여부와 모든 플레이어 스크립트 DLL·미리 컴파일된 관리 DLL 의 이름:MVID(`HotfixInjector.ComputeFingerprint`). 코드 빌드 ID 는 어셈블리 ID 를 정렬해 `+` 로 이은 값. 어셈블리에 map 기록 리소스를 넣어, Bee 가 이미 주입된 DLL 을 다시 넘기면 기록과 지금 내용·지문(어셈블리 이름 기준)을 대조하고, 다르면 주입 전에 보관한 원본(Library/CocoaHotfix/pristine)으로 되돌려 다시 주입한다. 원본이 없으면 `HotfixBuildMismatchException`(빌드 훅은 BuildFailedException, Clean Build 안내). DLL 은 하나씩 읽기→주입→쓰기→닫기, 참조는 메모리로 읽어 파일을 잠그지 않는다. 내용 해시는 해시 계산기 하나를 재사용(`HotfixIlHash.Hasher`, 같은 뜻의 짧은·긴 형식 정규화).
  - 빌드 훅 `HotfixBuildHook`(`IPostBuildPlayerScriptDLLs`): 실제 플레이어 빌드(outputPath 있음)에서만, 대체 폴더는 플레이어에 실제로 들어가는 사본인 `Temp/StagingArea/Data/Managed` 를 먼저 보고 없으면 Library/Bee/PlayerScriptAssemblies 를 보며 이번 플레이어 빌드의 어셈블리 이름 집합에 든 DLL 만. map 에 API 호환 수준을 기록. IL2CPP 이고 인터프리터가 없으면 기본으로 건너뜀(측정용 강제 옵션). 기준 빌드는 `HotfixBuilds/{폴더}/` 에 `hotfix-map.json`(지문, Development 여부 포함)·`injection-report.txt`·`assemblies.json` 을 남기고, 주입한 어셈블리와 그 참조만 `HotfixBuilds/store/{sha256}` 에 중복 없이 보관(PDB 는 설정). link.xml 보존 범위 `HotfixPreserveMode`(GeneratedOnly 기본 / OwnerTypes / All, `HotfixLinkXml`), 주입이 없어도 빈 link.xml 경로를 돌려준다. 자동 주입이 켜져 있으면 빌드마다 주입 함수 수를 경고로 남긴다.
  - 보고서: 늘어난 IL 과 생성물 수(Func/Action 과 값 타입 포함 수, Sig_N, 통로·전달 메서드, 추가 타입, `[Preserve]`, 자동 제외·통로 생략 수).
  - 에디터 주입(실험적, 기본 끔): 컴파일된 경로를 모아 `CompilationPipeline.compilationFinished` 에서 한꺼번에 주입하고 어셈블리별 map 을 남긴다. 테스트 어셈블리는 TestRunner 어셈블리 참조 또는 asmdef 의 `UNITY_INCLUDE_TESTS` 제약·`TestAssemblies` 참조로 판정(nunit 참조는 테스트 프레임워크가 있는 프로젝트의 보통 어셈블리에도 들어 있어 쓰지 않음), 플레이어 빌드의 스크립트 컴파일에는 반응하지 않음, 참조 폴더는 빌드 훅과 같은 목록, 도메인을 다시 읽은 뒤 주입이 사라졌으면 경고.
  - 설정 `HotfixSettings`(ProjectSettings/CocoaLibHotfixSettings.asset)과 화면 `Project Settings > Cocoa Lib > Hotfix`(라벨 캐시, 저장은 변경 프레임 뒤 한 번, 창을 닫을 때는 바로). 자동 주입을 켤 때 경고 다이얼로그(시스템 언어가 한국어면 한국어, 아니면 영어, `켜기` 를 눌러야 켜짐). Mono.Cecil 이 없으면 설치 안내, 메뉴 `Cocoa > Lib > Hotfix > Mono.Cecil 설치`(`UnityEditor.PackageManager.Client.Add`).
  - 부팅 때 올릴 DLL 은 code 슬롯 기록(확인 때 걸러져 실제로 받은 항목) ∩ 서명된 매니페스트의 이 빌드 .dll 이다. 확인 때 꺼짐·다른 앱 버전·크기 초과로 걸러진 DLL 이 이전 슬롯의 같은 해시 blob 으로 올라가지 않고, DLL 이 걸러져 PDB 만 남은 code 슬롯은 "패치 없음"(철회)으로 받아들여 다시 시작 요구·VerifyFailed 가 되풀이되지 않는다. `Apply()` 가 도중에 예외로 끝나면 모든 슬롯을 비운다. 부팅 가드의 실패 수는 연속 값이다(running=0 으로 끝난 실행 뒤에는 0 부터).
  - 주입기: `[BurstCompile]` 타입·메서드가 (전이적으로) 부르는 같은 어셈블리의 메서드 — 도달한 본문이 제네릭 인자·생성(newobj·initobj·box·constrained)·지역 변수·매개변수로 쓰는 같은 어셈블리 값 타입에서는 Burst 가 제네릭으로 닿을 수 있는 인터페이스 구현(명시적 포함)·Equals·GetHashCode·CompareTo·연산자만, 그 밖(관리 클래스를 받는 메서드, ToString)은 실제 호출로 도달할 때만 — 는 자동 주입과 타입에 붙인 `[Hotfixable]` 에서 빼고 경고하며, 메서드에 직접 붙인 `[Hotfixable]` 은 주입하되 경고한다(다른 어셈블리 헬퍼를 거치는 경로는 범위 밖). 컴파일러 생성 판정은 `[CompilerGenerated]`·'<' 로 시작하는 이름이라 제네릭 인터페이스의 명시적 구현을 주입하고, `[Hotfixable]` 을 직접 붙였는데 빠진 메서드는 경고(보고서·빌드 콘솔). 수식자가 붙은 virtual ref readonly 반환도 ref 반환으로 뺀다. private 중첩 열거형·델리게이트에는 통로 클래스를 만들지 않고, 원본 복사본 `Foo__orig` 에는 범위와 상관없이 통로를 만들며, 참조 타입 메서드 통로는 callvirt 로 null 검사를 남긴다. IL 해시는 실수 상수를 비트 값으로, 문자열을 길이 접두사로 적는다.
  - 빌드 훅은 주입·보관 중 모든 예외를 `BuildFailedException` 으로 바꾼다. 에디터 주입은 더 이상 주입하지 않는 어셈블리의 `*.hotfix-map.json` 을 지우되 읽지 못한 기록(I/O 오류)은 지우지 않고 건너뛰며, 원본 보관소는 되돌릴 때 PDB 시각도 갱신한다. Mono.Cecil 은 1.11.4(versionDefines, 설치 메뉴).
- Hotfix: 패치 빌더 `HotfixPatchBuilder`(메뉴 `Cocoa > Lib > Hotfix > 패치 빌드 (기준 빌드 선택)`). 패치 소스 폴더(프로젝트 루트의 HotfixPatches, Assets 밖)를 기준 빌드의 DLL 을 publicize 한 참조로 Unity 내장 Roslyn(Data/DotNetSdkRoslyn, Data/NetCoreRuntime)으로 컴파일하고, `HotfixPatchRewriter` 로 다시 쓴다: 짧은 분기를 넓힌 뒤 private 접근 → `__HotfixAccess` 호출(readonly 는 getter), 끝나면 다시 짧게 맞춤, `CocoaHotfixPatchEntry.Apply()` 생성(대상 어셈블리 빌드 ID 를 어셈블리마다 대조한 뒤 슬롯에 직접 대입, 다르면 -1). 거부: 시그니처 변경·기준 빌드에 없는 멤버(제네릭 타입의 T·제네릭 메서드 인자가 든 서명은 위치 표기 !0·!!0 으로 맞춰 비교하므로 `Singleton<T>.Instance` 같은 멤버는 찾음)·상한 초과(패치 DLL 안 타입의 필드와 패치 타입의 정적 필드는 허용 — 필드 타입에는 금지 규칙 적용, 정적 상태는 앱을 다시 켜거나 패치가 바뀌면 처음 값), 금지 호출(접두사 규칙 + 정확한 멤버 규칙: 리플렉션, `System.Linq.Expressions`, `System.Type`/`System.Delegate` 의 리플렉션 멤버, 반환·인자에 리플렉션 타입, P/Invoke·calli·엔진 밖 InternalCall, AndroidJava*, 네트워크, 프로세스, 결제·광고·인증·보안, Patch·Hotfix 기반 코드, 금지 이름 — 타입·메서드 이름 단위, 직렬화(BinaryFormatter·FormatterServices), TypeDescriptor, Unity.Collections.LowLevel.Unsafe, SendMessage·Invoke·문자열 StartCoroutine, 스레드 만들기·시작, Marshal·GCHandle 포인터 변환), 호출 대상을 찾지 못함(닫힌 쪽, InternalCall 은 엔진·런타임 어셈블리만), `<Module>` 의 메서드, 포인터 코드(포인터·pinned 지역 변수, localloc·cpblk·initblk), volatile 필드, readonly 쓰기, 슬롯·통로 필드 쓰기. typeof(GetTypeFromHandle), `typeof(X).Name`, GetCustomAttribute 계열, Thread.Sleep 은 허용. 빌드 전에 이전 결과를 지우고, 기준 빌드의 Development 여부와 (기준 빌드에 기록한) API 호환 수준의 시스템 참조로 컴파일하며, 재작성기가 호출 대상을 찾도록 컴파일 참조 폴더를 모두 해석기에 넣고(출력은 비동기로 읽어 시간 제한이 실제로 걸림), publicize 참조는 본문을 비운다. 결과 옆에 게시 명세(publish.json, 최상위 buildId 는 비우고 code 항목에만)를 쓴다. 금지 규칙을 참조에 나오는 모든 타입(제네릭 인자 — 16 단계를 넘게 중첩되면 거부, 필드·반환·매개변수 타입, 배열·ref 안쪽)과 패치의 지역 변수·필드·시그니처 타입에도 적용하고, 금지 이름은 필드와 바깥 타입 사슬에도 적용한다(패치 검사는 네임스페이스를 보지 않음 — 주입 쪽보다 좁음). `dynamic`(Microsoft.CSharp, CallSite, System.Dynamic), `MemoryMarshal`·`CollectionsMarshal`·`GetUninitializedObject`, `UnityEngine.WWW`, 이름 문자열로 타입을 만드는 `ScriptableObject.CreateInstance(string)`·`AddComponent(string)`, 서드파티 광고·결제·인증 SDK(MaxSdk, GoogleMobileAds, Unity Ads, IronSource·LevelPlay, Facebook, Play Billing, GooglePlayGames, AppleAuth, Firebase.Auth)를 막는다. 구조체 private 생성자를 주소에 바로 부르는 호출은 `call N_` + `stobj`, 구조체 필드 쓰기·`+=`(dup)는 주소로 보고, readonly 기본 타입·readonly struct 필드의 멤버 호출(ldflda)은 getter 값 복사본의 주소로 바꾼다. Roslyn 은 `-utf8output`. 게시 명세는 그 자리의 이전 publish.json 에서 code 항목만 바꾸고 나머지(채널 전체 스냅숏)를 보존한다(없으면 경고).
  - 에디터 시험 경로: `에디터에서 패치 시험 (서명 없음)` — 에디터 주입 결과로 패치를 만들고 Play 모드에서 서명 없이 올린다(`UNITY_EDITOR` 전용, `HotfixBootStatus.AppliedUnsignedInEditor`).
  - Suggest Patch Targets: `PlayerBuildInterface.CompilePlayerScripts`(기준 빌드의 Development 여부와 같은 옵션)로 지금 소스를 컴파일해 Deferred 로 읽고 기준 빌드의 원래 IL 해시와 비교하고, 바뀐 주입 함수 목록과 패치 스텁(PDB 로 찾은 원본 본문 복사, this. → self.)을 HotfixPatches/Suggested 에 만든다. 기준 빌드는 지금과 같은 라이브러리 버전으로 만든 것이어야 한다(IL 해시 형식이 바뀌면 모두 바뀐 것으로 보임).
- Patch: 서명 도구. batchmode CLI `PatchSignerCli.GenerateKey`/`Publish`(출시용 키), 에디터 메뉴(개발용 dev- 키만: 키 만들기, Trust Store 에 공개키 넣기 — Resources 폴더는 AssetDatabase 로 만듦, 게시 명세로 폴더에 게시). code 항목 서명 직전 검사기 `HotfixCodeEntryCheck`(항목의 buildId 로 기준 빌드를 찾아 그 어셈블리·Unity·시스템 참조로 해석, 진입 타입, 진입 메서드 모양 — 생성기가 만드는 순서 그대로(빌드 ID 확인 → `ldnull; ldftn; newobj; stsfld` → 대입 수 반환)만 받고, ldftn 한 패치 메서드가 슬롯 델리게이트(Invoke) 시그니처와 맞는지도 봄 —, 금지 호출, `<Module>`, `HotfixPatchRewriter.Inspect`). 개인키가 프로젝트(Assets, 임베디드·로컬 패키지 — CocoaLib 자신은 제외)에 있으면 빌드 실패(`PatchKeyGuard`, `IPreprocessBuildWithReport`, 핫픽스 주입을 켰거나 `PatchTrustStore` 에셋이 있을 때만). 글자 파일(.cs .json .xml .txt .pem .key .asset .yaml .unity .prefab .md .csv 등)은 4MB 까지 전체에서(UTF-16 BOM 포함) RSA XML(RSAKeyValue·D·P 가 모두 있을 때 — .cs 문자열 상수 포함, 소스도 같은 규칙), PEM 개인키, 머리글 없는 PKCS#8·PKCS#1 Base64(PKCS#1 은 길이와 상관없이 맞는 "IBAAKCA" 표식)를 찾고, 모든 파일의 머리에서 바이너리 DER 개인키(PKCS#1·PKCS#8·SEC1·PKCS#12 — .p12 .pfx 포함)를 본다. 결과는 (경로·크기·수정 시각)으로 캐시하고 .meta 는 제외하며, 설정 `개인키 검사 제외 경로`(서드파티 테스트 인증서, Android 서명용 .keystore 등 — Windows·macOS 는 대소문자 무시)와 읽지 못한 파일은 건너뛴다. 표식 문자열은 소스·테스트에서 쪼개 써 자기 자신을 잡지 않는다.
- Samples~/Hotfix: 일부러 넣은 버그(`BattleMath.ApplyDamage`) → `[HotfixPatch]` 패치 템플릿(private 필드, UnityEngine `Mathf`·`Debug` 사용) → 패치 빌드 → dev 키 서명 → 로컬 폴더 게시 → 다시 켜면 고쳐지는 샘플과 에디터 빠른 시험 순서. README 에 롤백은 원본 코드로 돌아감(이전 패치 아님), 플랫폼별 기본 경로(macOS 는 .app 안, Android 는 http Base Url), 게시 명세는 채널 전체 스냅숏이라 기존 명세와 합쳐 게시해야 함을 적었다.
- 테스트: `PatchManifestValidatorTests`(RSA-3072 서명 왕복, 변조 바이트·값, 다른 키, 모르는 키, 릴리스의 dev- 키, 스키마·채널, 만료·만료 없음, 옛·같은 sequence, 앱 버전, buildId, 예약·잘못된 항목, 부팅 재검증의 채널·buildId·만료 유예·sequence, 항목 필터, 중단된 다운로드, 해시 불일치), `PatchCacheSlotsTests`(올리기·되돌리기·blob 공유·정리·중단 복구·예약 id·Restamp·blob 크기·hex·손상 blob 삭제·.tmp 복구), `PatchClientTests`(폴더 서버 전체 흐름, 확인만 하고 적용하지 않아도 부팅 때 기존 슬롯 사용, 킬 스위치 켜기 불가·재시작 유지·state 변조, 서버 다운 시 서명된 슬롯에서 다시 만든 값, config 파일 변조, 크기 상한, 옛 계획 거부, 꺼진 상태의 코드 철회, handler 실패 되돌리기, 빠진 항목), `MasterTablePatchHandlerTests`(부팅 재적용의 서명·해시 재검증 포함), `HotfixBootGuardTests`, `HotfixEditorPolicyTests`(경고문 원문, 개인키 가드와 머리글 없는 Base64·.meta·자기 패키지 제외·UTF-16·.cs 태그, code 항목 서명 검사기·buildId, 환경변수 키 규칙·권한 600, sequence 자동 증가). 3차 리뷰 회귀: appId 확인·부팅, 부팅 appVersion·항목 규칙 재적용, 같은 sequence 다른 내용 거부, 중복 항목, 시각 정규화, 업데이트 뒤 옛 버전 슬롯·인라인 무시, 다른 앱 매니페스트, 전송 예외(DownloadFailed·staging 정리), 바뀌지 않은 blob 변조 감지·재다운로드, 같은 캐시 루트 잠금, 원격 설정 재시도, manifest.pack 손상, 미등록 테이블 건너뛰기, Commit 전 되돌리기 파괴, 연속 실패 판정, 명세 sequence·appId·만료 규칙, 키 가드(PKCS#1 길이 변형, DER, 4MB 전체, 제외 경로, .cs 안 XML, 패치 사용 여부). 4차 리뷰 회귀: 채널을 오간 뒤 같은 sequence, latest 묶음 소실 뒤 같은 sequence·다른 내용 거부, 같은 루트 두 클라이언트의 하한 유지, 읽지 못한 blob 보존, 서명 상한 옵션 거부, 키링 미준비 때 원격 설정 재시도, 이미 받은 미등록 테이블 유지, 채널을 오간 뒤 부팅 채널의 킬 스위치·인라인 설정, 계속 읽지 못하는 blob 다시 받기.
- 테스트(Mono.Cecil 이 있을 때, `CocoaLib.Hotfix.Editor.Tests`, UniTask 참조): 픽스처 어셈블리 `HotfixTestFixture` 에 실제로 주입해 `Assembly.Load(byte[])` 로 올린 매트릭스 `HotfixInjectorTests`(패치 없을 때 동작 동일·할당 0, 정적, 인스턴스, 구조체 ref this, ref/out/in, try/finally 안 return, 첫 명령어로 돌아오는 분기, async·IEnumerator 스텁, virtual override, 인자 17 개, 프로퍼티, 클래스 단위 표시, 원본 복사본, dup 프롤로그·짧은 형식, 통로 범위 4 가지·readonly getter·[NoHotfix]/금지 이름 제외·AggressiveInlining, 자동 제외, 내용 해시·빌드 ID·지문(MVID 보존), 이미 주입된 DLL 의 재사용과 불일치 예외, 원본 보관소로 다시 주입, link.xml 범위, 보고서 수, 기준 빌드 저장소 중복 제거·복원, 원래 IL 해시), `HotfixTargetSelectorTests`, `HotfixPatchRewriterTests`(private 필드·정적 필드·메서드·구조체·private 중첩 타입 통로, 짧은 분기 안 private 쓰기 8 번, typeof 허용, Expression·get_Assembly·Delegate.Method·Reflection 시그니처 거부, volatile·readonly 쓰기·슬롯 필드 쓰기·금지 이름 거부, P/Invoke·InternalCall(어셈블리 기준, 네임스페이스 위장 거부)·찾지 못한 대상 판정, 직렬화·SendMessage·문자열 코루틴·Unsafe 컬렉션 거부와 완화 규칙, `<Module>.cctor`·포인터 코드 거부, 진입 메서드의 델리게이트 아닌 생성 거부, 서명 직전 Inspect, 다른 빌드면 -1, 시그니처 변경·금지 호출·필드·통로 없음·상한·중복 거부), `HotfixRuntimeTests`(서명 게시 → 슬롯 → 부팅 적용, 디스크 변조, 모르는 키, 만료 유예·채널, 킬 스위치, 실행기 없음, 크래시 롤백(코드 슬롯 비움, 꺼진 목록 유지), 확인만 하고 적용하지 않거나 다운로드가 실패해도 기존 패치 유지, 실패 경로의 LogAssert, 금지 호출을 끼운 code 항목 서명 거부), `HotfixSuggestTests`. 3차 리뷰 회귀: 구조체 private 생성자(지역·ref self, stobj), 계산값 stfld·dup +=, null 대상 private 호출의 NullReferenceException, readonly 기본 타입 ldflda, __orig 통로 호출, 진입 메서드 슬롯 시그니처 불일치, dynamic·MemoryMarshal·CollectionsMarshal·GetUninitializedObject·SDK·WWW 거부, 타입 인자·배열·형 변환·필드·바깥 타입 금지 이름·이름 문자열 팩토리, 금지 지역 변수 타입, Burst 호출 전이 제외, modreq ref readonly 반환, 명시적 인터페이스 구현 주입, 중첩 열거형·델리게이트 통로 없음, 직접 표시 제외 경고, IL 해시 실수 비트·문자열 경계, PDB 만 남은 슬롯·앱 버전 철회 DLL 미적용, Apply 도중 예외 시 슬롯 비움. 4차 리뷰 회귀: 제네릭 타입 멤버(T, !!0) 찾기·서명 이름 정규화, 진입 메서드 모양 변조(ldstr·ldc·개수·끼워 넣기) 거부, Burst 제네릭 인자 구조체 제외(인터페이스 구현만, 관리 클래스 경로·ToString 은 주입)·타입 표시 제외·직접 표시 경고, 깊은 제네릭 중첩 거부, 읽지 못한 에디터 map 기록 보존.
- Patch: 선택 계약 `IPatchEntryDependency`(`IsNeeded(entry, accepted)`). 같은 종류의 다른 항목에 딸린 항목을 handler 가 거를 수 있게, `PatchClient` 가 그 종류의 CheckEntry 를 마친 뒤 받아들인 항목 목록과 함께 묻고 false 면 그 항목을 받지 않으며(`PatchStatus.Disabled`) 슬롯 기록에서도 뺀다. 구현하지 않은 handler 는 바뀌지 않는다.
- Hotfix: IL2CPP 코드 핫픽스(HybridCLR 10.x 연동, 선택). 범위는 기존 주입 방식 그대로이고 HybridCLR 는 패치 DLL 실행기로만 쓴다.
  - 런타임 `CocoaLib.Hotfix.HybridCLR`(정의 기호 `COCOALIB_HYBRIDCLR`, `com.code-philosophy.hybridclr` `[10.0.0,11.0.0)`): `HybridClrHotfixAssemblyLoader` 가 IL2CPP 플레이어의 `SubsystemRegistration` 에 플랫폼 실행기로 등록된다(`HotfixRuntime.Loader` 에 직접 넣은 값이 먼저). HybridCLR 를 켠 빌드의 표시(`__HotfixHybridClr`, `HotfixRegistry.IsHybridClrBuild`)가 있을 때만 동작하고, `Assembly.Load(dll)`(PDB 는 넘기지 않음)과 AOT 메타데이터 보충 `RuntimeApi.LoadMetadataForAOTAssembly(…, HomologousImageMode.SuperSet)`(이미 보충한 어셈블리는 성공).
  - 메타데이터 보충 계약 `IHotfixAotMetadataLoader` 와 code 항목 `aotmeta.{어셈블리}`(`HotfixNames.AotMetadataPrefix`). 부팅은 서명된 매니페스트가 이 빌드에 요구하는 aotmeta 를 전부 받아 두고 해시가 맞아야 패치보다 먼저 보충하고, 빠지면 `LoadFailed`·해시가 다르면 `VerifyFailed`·보충 실패면 `LoadFailed` 로 패치를 올리지 않는다. Mono 실행기는 aotmeta 를 읽지 않는다. `HotfixPatchHandler` 는 aotmeta id·PE 형식·상한(`MaxAotMetadataBytes`, 기본 16MB)을 보고, 같은 빌드의 패치 DLL 을 받지 않으면 aotmeta 도 받지 않는다(Patch 의 선택 계약 `IPatchEntryDependency`).
  - 에디터: 설치 메뉴 `Cocoa > Lib > Hotfix > HybridCLR 설치 (IL2CPP 핫픽스)`(git URL `#v10.0.0`, 도메인을 다시 읽은 뒤에도 `HybridCLR/Installer...` 안내를 이어 감), 빌드 준비 메뉴 `HybridCLR 빌드 준비 (Generate All)`(임시 빌드 뒤에 쓰이는 AOT 제네릭 참조 파일이 새로 생기거나 바뀌었으면 지문이 달라지므로 한 번 더 실행하라고 알리고, 아니면 기록이 이번 실행에서 갱신됐는지 확인하고 MethodBridge.inc 해시를 적음), HybridCLR 에디터 API 를 잇는 선택 어셈블리 `CocoaLib.Hotfix.Editor.HybridCLR`(콜백 `HotfixHybridClr`). IL2CPP 빌드는 HybridCLR 가 켜져 있으면 주입한다.
  - 브리지 검사: Generate/All 의 임시 빌드(`Temp/HybridCLR/StrippedAOTDllsTempProj`)는 빌드 전 단계에서 "진행 중" 을 쓰고, 주입만 하고 기준 빌드로 보관하지 않으며 플레이어 지문과 진단용 슬롯 시그니처를 `Library/CocoaHotfix/hybridclr-bridge-slots.json` 에 기록한다(주입이 꺼졌거나 대상이 없으면 "주입 없음"). 출시 빌드는 지문이 같고 대상이 같고 `MethodBridge.inc` 가 기록 뒤에 만들어졌고 `__N2M_` 브리지가 있어야(메뉴로 실행했으면 해시도 같아야) 통과하고, 아니면 빌드를 멈춘다(설정 `브리지 검사(출시 빌드)`, 끄면 경고). 결정적 컴파일이 꺼져 있으면 경고한다(`PlayerSettings.UseDeterministicCompilation` 은 internal 이라 리플렉션, 실패하면 ProjectSettings.asset). HybridCLR 여부를 지문에 넣어 Bee 가 다른 조건의 주입 DLL 을 다시 쓰지 않게 했다.
  - HybridCLR 기준 빌드의 주입: 표시 타입을 넣고, HybridCLR 가 public 이 아닌 메서드의 인터프리터 → AOT 브리지를 만들지 않으므로 제네릭이 아닌 타입의 internal 계열 비제네릭 메서드·생성자·접근자에도 통로를 만든다(`HotfixInjectionOptions.HybridClr`, 같은 통로 범위 규칙, 판정은 `HotfixAccessRules.IsDirectlyCallable` — 제네릭 메서드·제네릭 타입의 메서드는 브리지가 있어 직접 호출). 재작성기는 그런 호출을 통로로 바꾸고(없으면 오류), 서명 직전 검사(`HotfixPatchRewriteOptions.HybridClr`)는 직접 호출을 거부한다. 통로는 가상 호출이므로 통로로 바꿔야 하는 가상 메서드의 base 호출(`call`)은 Mono·HybridCLR 모두 재작성 오류로 막는다(무한 재귀 방지). link.xml 은 생성 델리게이트(`__HotfixSlots/Sig_N`)와 표시 타입도 보존한다. Mono 빌드는 바뀌지 않는다.
  - 보충 메타데이터: 출시 빌드 끝(`IPostprocessBuildWithReport`, 순서 100)에 잘라낸 AOT DLL(`AssembliesPostIl2CppStrip/{대상}`)을 그 기준 빌드에 보관한다(`aot-metadata.json`, store/). 패치 빌더는 패치의 제네릭 인스턴스(중첩 포함, 진입 타입의 슬롯 델리게이트 인스턴스 제외) 정의 어셈블리를 형식 전달까지 따라가 골라(보관본에 없는 facade 는 HybridCLR `Data~/NetStandard`·Unity Facades 에서, 끝내 못 찾으면 패치 빌드 실패) `aotmeta/` 와 게시 명세에 넣고(`AOTAssemblyMetadataStripper` 로 줄이기 — 설정, 항목 상한 설정, 항목별 크기와 기기 메모리 추정 로그), 서명 직전 검사는 aotmeta 바이트가 보관본 또는 그것을 줄인 결과와 해시가 같아야 서명한다(제네릭 메서드 본문은 인터프리터가 실행하므로).
  - 설정 화면에 HybridCLR 상태(설치·Installer·enable·결정적 컴파일·빌드 준비 기록)와 IL2CPP 항목, `HotfixMap.hybridClr`. 문서의 "Mono 에서만 실행" 을 "Mono, 또는 IL2CPP + HybridCLR" 로 고치고 `HotfixPatchAttribute` 주석의 패치 소스 기본 경로를 프로젝트 루트 `HotfixPatches` 로 바로잡았다. Hotfix 샘플 README 에 IL2CPP 절차를 더했다.
- 테스트: `HotfixHybridClrTests`(임시 빌드 감지, 슬롯 시그니처 — Func/Action·생성 델리게이트, 브리지 기록·검사의 지문·대상·진행 중·주입 없음·MethodBridge.inc 시각·`__N2M_`·해시, 임시 빌드 시작·주입 없음 기록과 출시 빌드 중단·경고, Generate/All 마무리 확인, HybridCLR 주입 표시·internal 메서드 통로·link.xml, 재작성기의 internal 호출 통로화·internal 제네릭 메서드와 제네릭 타입의 internal 메서드 직접 호출·가상 메서드 base 호출의 통로화 거부·서명 직전 직접 호출 거부·통로 없음 오류, AOT DLL 보관·aot-metadata.json·서명 직전 해시 대조, 중첩 제네릭과 형식 전달·보관본 밖 facade(netstandard2.1)·못 찾은 정의 보고, 진입 타입 제외, 패치 빌더 항목·상한·정의 없음 실패), `HotfixRuntimeTests`(aotmeta 를 패치보다 먼저 보충, 보충 실패·요구된 aotmeta 누락 시 패치 미적용, Mono 실행기의 aotmeta 무시·보충 실행기의 해시 대조, DLL 을 받지 않으면 aotmeta 도 받지 않음, handler 의 aotmeta id·상한·PE 검사, 검사기 없는 aotmeta 서명 거부, 플랫폼 실행기 우선순위, HybridCLR 빌드 표시 감지).

### Changed
- 공용 도우미로 중복 코드를 모았다(코어 `Cocoa.Lib.Util`): `SafeEvent`(구독자마다 따로 try/catch 해 부르고 로그를 남김, `GetCachedInvocationList` 로 할당 없는 경로), `AtomicFile`(임시 파일 + 디스크 내림 + Replace/Move 원자적 쓰기, 원본 없이 남은 `.tmp` 복구 읽기, 안전한 삭제, `Utf8NoBom`), `BackgroundWork.Run`(WebGL 은 그 자리에서), `HashUtil`(ToHex·HexEquals·SHA-256·HMAC·FNV-1a), `PersistentHost`(DontDestroyOnLoad 호스트, 종료 중에는 만들지 않음), `AsyncCompat`(Task/UniTask 공용 NextFrame·FromResult·Forget 등), 컬렉션 `IndexedRegistry<T>`(O(1) 등록·해제와 순회 중 변경에 안전한 알림). Save·Security·Diagnostics·UI·Sound·Patch·Hotfix·Network·Ads·Push·Addressables·Localization·Reddot·Desktop·SpriteAnimation 이 같은 일을 하던 자기 복사본 대신 이것을 쓴다.
- 에디터 공용 도우미(`Editor/Common`, `Cocoa.Lib.Editor`): JSON 파서·작성기 `EditorJson`(MiniJson·TableJson 을 하나로), 코드 생성 `CodeGenUtility`(C# 키워드·식별자·문자열 이스케이프·바뀐 파일만 쓰기), `EditorAssetPaths`(EnsureFolder·경로 정리), 문자열 선택 드로어 기반 `StringPickerDrawer<T>`(ReddotKey·SpriteAnimationName 드로어). `CocoaLib.Localization.Editor` 가 `CocoaLib.Editor` 를 참조한다.
- Log: 색을 넘기지 않으면 레벨별 기본색(Warning 노랑, Error 빨강)을 쓴다. 같은 색을 넘기던 인자 367 곳을 지웠다.
- Patch: 서명 확인·채널/appId·앱 버전 확인 단계를 `Validate` 와 `VerifyStored` 가 함께 쓰고(경로별 차이는 그대로, `VerifyStored` 도 빈 서명을 거부), 부팅 때 "슬롯 기록 ∩ 서명된 매니페스트" 규칙을 `PatchSlotVerifier.GetSignedRecordedEntries` 한곳에서 정한다(원격 설정·테이블·카탈로그·핫픽스). `PatchJson`, code 항목 분류 `HotfixNames.ClassifyEntryId`·`LooksLikePe`(`HotfixEntryKind`), 세션 키·메뉴 경로·Library 경로 상수(`HotfixNames.EditorPatchSessionKey`, `HotfixSettings.MenuRoot`·`LibraryFolder`·`LibraryPath`)를 한곳에 두었다. Cecil 도우미는 `HotfixCecil`.
- Patch: 받기 버퍼를 Content-Length 로 미리 잡는다(상한을 준 요청만, 최대 16MB). 256KB 넘는 바뀌지 않은 blob 은 읽기와 해시를 스레드 풀에서 한다. 에디터 주입기는 DLL·PDB 를 한 번만 읽는다.
- Addressables: ResourceHandler 와 AssetGroupManager 의 콜백 디스패치(`AssetCallbackDispatcher`), FactoryLoader 와 AddressableSoundLoader 의 로드 장부(`AssetBridgeLedger`)를 공용 내부 타입으로 모았다.
- SpriteAnimation(에디터): 두 굽기 도구의 아틀라스 배치·픽셀 처리(`AtlasPacker`·`PixelOps`), 스프라이트 하위 에셋 재사용(`SubAssetSpriteWriter`), 페이지 쓰기·임포터 설정(`GeneratedPages`·`TextureImporterEdit`), 굽기 진입 틀(`BakeRunner`·`BakeProgress`·`SpriteBakeException`), 파생 에셋 소유 기록(`DerivedAssetOwnership`·`ProjectAssetCache<T>`)을 하나로 모았다. 굽기 결과(배치·픽셀·서명)는 같아 기존 시트가 다시 굽기 대상이 되지 않는다. 타임라인·변형 에셋은 런타임 기반 클래스 `SpriteSheetDerivedAsset` 을 상속한다(직렬화 이름 그대로, 다시 저장하면 YAML 필드 순서만 바뀜). 원본 칸은 `ISpriteSheetSourceFields` 로 한 번만 다룬다.
- SpriteAnimation·Spine: 재생 결과를 `AnimationEndReason` 하나로 합치고 콜백·대기 처리를 `PlaybackCallbacks` 로 함께 쓴다.
- Localization: `AutoLocalizedText`·`AutoLocalizedDropdown` 이 `LocalizedComponentBase` 를 상속하고, TMP 폰트 적용·드롭다운 옵션 채우기를 함께 쓴다. `async void`/UniTaskVoid 를 `AsyncCompat.Forget` 으로 시작하는 메서드로 바꿨다.
- Reddot: 조상 무효화를 위상 버전으로 O(1) 로 바꿨다. 디버거 창과 레지스트리 미리보기가 트리 하나(`ReddotTree`)를 쓰고, 런타임 트리는 Layout 때만, 검색은 결과를 기억해 다시 걷지 않으며, 플레이 중 다시 그리기는 초당 10 번까지.
- 성능: MaxRects 배치의 가지치기를 새로 나뉜 사각형만 보게 하고(결과 동일), 타임라인 굽기에도 면적 가지치기를 넣고, 굽기마다 프로젝트 검색을 한 번만 하며, 변형 미리보기 캐시를 LRU(약 192MB)로 바꿨다. 사운드·UI 뒤로 가기 이벤트는 호출 목록을 캐시해 알릴 때 할당하지 않는다.
- 800 줄 넘는 파일을 역할별 partial 파일로 나눴다(Scheduler, SoundManager, CrashReporter, TableGenerator, PatchClient, HotfixInjector, HotfixPatchRewriter, HotfixTargetSelector, AssetLoader, SpriteSheetBaker, SpriteTimelineBaker, SpriteSheetVariantBaker, SpriteAnimationState, SpineAnimator, 스프라이트 에디터 창들, ReddotManager, Localizer, LocalizedFonts, LocalizationTableSync, DesktopWindow). 동작은 바뀌지 않는다.
- 저장소에 AI 작업 하네스 `Harness~/`(Unity 가 가져오지 않는 폴더)를 두었다: 작업 안내 `GUIDE.md`, 실제 Unity 6000.3 DLL 과 Roslyn(C# 9)으로 모든 asmdef 를 7 가지 구성(에디터/플레이어, 선택 패키지 있음·없음, UniTask 없음)에서 컴파일하고 NUnit 테스트를 도는 `build.py`·`check.sh`.

### Removed (호환성이 깨지는 변경과 옮길 곳)
- `IUIButton` → `IUI` 를 구현하고 버튼 콜백은 직접 등록. `UniRange<T>` → 직접 만든 구조체나 `(T start, T end)`.
- `Factory<T>.IsExist(id)` → `CanCreate(id)`(등록 여부만 보려면 새 `IsRegistered(id)`). `Factory<T>.GetIDs(Type)`, `DuplicateCheck()` → `ResetToDefault` 가 null·빈·중복 ID 를 이미 알린다.
- `LogLevel` 이 internal 이 됐다.
- `IUniObservableCollection<T>.ItemReplaced` → `IUniObservableList<T>`(UniObservableList) 나 구체 타입의 이벤트. UniObservableQueue·Stack·HashSet 은 `UniObservableCollectionBase<T>` 를 상속한다(공개 멤버·저장 데이터 그대로).
- `Cocoa.Lib.Patch.PatchHash` → `Cocoa.Lib.Util.HashUtil`(`ToHex`·`HexEquals`·`Sha256Hex`). `PatchFiles.WriteAtomic`·`ReadOrNull`·`RunBackground`·`TryDelete`·`TryDeleteDirectory` → `AtomicFile.TryWriteAllBytes`·`ReadAllBytesOrNull`·`TryDelete`·`TryDeleteDirectory`, `BackgroundWork.Run`.
- `PatchStateStore` 가 internal 이 됐고 `Accept(manifest, utcNow)` 는 지웠다. `PatchCacheSlots.ReadActive` → `PatchSlotVerifier.ReadVerified`. `PatchCacheSlots.HasPrevious`, `HotfixLinkXml.CountPreservedEntries` 는 internal(테스트 전용이었음).
- `AssetGroupManager.LoadSprite`·`LoadTexture`·`LoadSpriteAtlas`·`LoadMaterial`·`LoadFont`·`LoadAudioClip`·`LoadAnimationClip`·`LoadTextAsset`·`LoadPrefab` → 같은 인자로 `Load<T>`(LoadPrefab 은 `Load<GameObject>`).
- AdManager 가 0.9.x·0.10.x 의 옛 광고 대기 시간 기록을 옮기지 않는다. 그 버전에서 바로 올리면 배치별 대기 시간이 한 번 초기화된다. 옛 키를 지우려면 `new PlayerPrefsSaveStorage(PlayerPrefsSaveStorage.DefaultKeyPrefix).Delete("cocoalib_ads_cooldown")`.
- `SpritePlayResult`·`SpinePlayResult` → `Cocoa.Lib.Common.AnimationEndReason`(이름·값 같음). `SpriteAnimHandle.OnEnd`·`SpineHandle.OnEnd` 는 `Action<AnimationEndReason>`, 두 `WaitAsync` 는 `AnimationEndReason` 을 돌려준다.
- `SpriteSheetVariantBaker.IsVariantPage` → `SpriteSheetBaker.IsGeneratedPage`. `GifDecoder.Decode(byte[])`·`GifFrame.Rgba`·`GifImage.GetPixels32` → `GifDecoder.Decode(data, onFrame)` 와 `GifDecoder.ToColor32BottomUp`. `SpriteSheetVariantAsset.SetOwnedOutput` 은 `IEnumerable<string>` 을 받는다.
- 안에서만 쓰던 공개 멤버를 좁혔다: `SpriteSheetCreator.IsImagePath`·`CreateImageSource`·`ApplyPixelArtPreset`·`CreateDefaultClips`, `SpriteColorSwap.Glob`·`TryMapColor`, `SpriteSheetSourceRules.ToSpriteName`, `SpriteSceneCreator.IsPixelArt` 는 private, `SpriteAnimationState.MoveLoopStop`·`FoldSwapTime` 은 internal. `SpriteSheetBaker.DescribeSource` 는 `ISpriteSheetSourceFields` 를 받는다(호출 코드는 그대로 컴파일, 바이너리 시그니처만 바뀜).
- 에디터: `TableJson` → `EditorJson`, `SpriteSheetCreator.EnsureFolder` → `EditorAssetPaths.EnsureFolder`, `SpriteSheetSourceRules.NormalizePath` → `EditorAssetPaths.Resolve`, `SoundEditorTools.NormalizePath`·`GetParentFolder` → `EditorAssetPaths.Normalize`·`GetParent`, `SpriteEditorGui.ToIdentifier` → `CodeGenUtility.ToPascalIdentifier`.
- `ReddotManager` 의 int ID 오버로드(`Key`·`On`·`Off`·`SetCount`·`GetCount`·`IsOn`) → 다시 컴파일만 하면 long 오버로드로 묶이고 키 문자열도 같다. `ReddotAction.SetId(long)` 이 생겨 `SetId('c')` 처럼 char 를 넘기면 키가 `X#c` 가 아니라 `X#99` 가 된다(문자 ID 는 문자열로 넘길 것). `ReddotBadge.SetId(int)` 는 UnityEvent 연결 때문에 남겼다.
- `LocalizedFonts.GetGroup()` → `LocalizedFonts.Current`. `AutoLocalizedText`·`AutoLocalizedDropdown` 의 기반 클래스가 `LocalizedComponentBase` 로 바뀌었다(소스·프리팹 영향 없음).
- Desktop: 쓰이지 않던 네이티브 선언·상수, `DesktopMessageThread.IsRunning`, `DesktopTray.CreateDetachedItem`·`SimulateCommand`·`SimulateLeftClick` 를 지웠다.

### Fixed
- `RemoteConfig.Changed`·`PatchKillSwitch.Changed`, SoundManager·UIBackHelper·Desktop 이벤트: 구독자 하나가 예외를 던지면 뒤 구독자가 알림을 못 받던 문제(킬 스위치를 놓칠 수 있었음).
- `HotfixBootGuard` 가 끊긴 쓰기로 남은 `.tmp` 를 복구하지 않아 실패 횟수와 꺼진 패치 목록을 잃던 문제.
- CrashReporter 가 report.json 을 그 자리에서 다시 써 도중에 꺼지면 보고서가 깨지던 문제(원자적 쓰기, 깨진 임시 파일은 시도 횟수 0 으로 처리).
- 스프라이트 시트 굽기의 픽셀 해시가 `unchecked` 가 아니라 checked 연산 프로젝트에서 `OverflowException` 이 나던 문제와, 한 장에 아무것도 들어가지 않을 때 배치가 끝나지 않던 문제. 추가 원본의 "파일 없음" 판정이 굽기가 받아들이는 기준과 같아졌다.
- Spine `WaitAsync` 가 취소될 수 없는 토큰에도 취소를 걸던 문제.
- 생성기(레드닷·스프라이트 애니메이션 상수)가 내용이 같아도 파일을 다시 써 재컴파일을 일으키던 문제, 레드닷 키에 줄바꿈·탭이 있으면 생성 파일이 컴파일되지 않던 문제.
- SoundManager 가 채널 열거형에 빈 값이 생기면 배열 밖을 읽던 문제(`EnumIndex.SlotCount`).
- `ReddotAction.SetId` 가 같은 값의 int·long 을 바뀐 것으로 보아 Enable 트리거가 두 번 돌던 문제.
- Google 시트 응답이 깨졌을 때 잘린 데이터로 테이블을 만들던 문제(이제 "JSON 파싱 실패" 로 알림, 빈 응답도 실패).


## [0.12.1] - 2026-12-18

### Added
- SpriteAnimation: 재생을 끊지 않는 시트 교체 `SwapSheet(sheet)`(`SpriteAnimatorBase`, `SpriteAnimationState`). 트랙마다 지금 애니메이션, 경과 시간, 핸들과 콜백, 큐를 유지하고 새 시트의 같은 이름으로 이어 그리며, 바꾼 시각까지 보낸 이벤트는 다시 보내지 않는다. 새 시트에 없는 이름의 트랙만 Interrupted 로 끝나고(큐는 그 항목만), 마지막 프레임을 보여 주던 트랙은 같은 이름의 프레임을 찾는다. 길이가 다르면 `FoldSwapTime`(반복은 바퀴 수 유지·바퀴 안 위치를 나머지로, 아니면 자름)으로 접는다. 기존 `Sheet` 교체 동작은 그대로다.
  - Update 도중(이벤트·시작·반복·종료 콜백 안)에 부르면 -1 을 돌려주고 그 Update 가 끝난 뒤 바꾼다(재생 중인 애니메이션의 단계 번호가 새 애니메이션에 섞이지 않게). 미루는 동안 `HasPendingSwap` 이 true 이고 `Sheet`(State·애니메이터 모두)는 이전 시트이며, 적용되면 `SheetSwapped` 가 오고 애니메이터가 이를 받아 `Sheet` 를 맞춘다. `Sheet` 에 대입하면(같은 값이어도) 미룬 교체가 취소된다. 반복 뒤 지연 대기열의 넘어갈 시각은 `MoveLoopStop` 으로 바퀴 수 기준을 유지해 새 길이에 옮긴다.
  - `SpriteSheetAsset.Prewarm()`: 이름 찾기와 모든 애니메이션의 재생용 시간표를 미리 만들어, 스킨을 처음 갈아입을 때의 비용을 로딩으로 옮긴다.
- SpriteAnimation: 스킨 시트를 굽는 변형 에셋 `SpriteSheetVariantAsset`(`Create > Cocoa > Lib > Sprite Sheet Variant`)과 색 바꾸기 규칙(`SpriteColorSwapRule`: 색 대응표, 허용 오차, 프레임 이름 패턴, 피벗 기준 포함·제외 영역). 원본 시트의 프레임·애니메이션을 이름, 피벗, 기준점, 길이, 이벤트 그대로 옮기고 그림만 바꾼 결과 시트를 만든다.
  - 결과 텍스처는 원본 텍스처와 같은 크기·같은 자리에 쓰고(중복 제거로 함께 쓰던 그림이 규칙 때문에 달라지면 덧붙임 텍스처), 임포트 설정은 원본을 따른다. 표시는 `cocoalib.variant:에셋GUID`, 스프라이트는 변형 에셋의 하위 에셋이다.
  - 결과 시트의 다른 것은 건드리지 않고, 남의 이름과 겹치면 덮어쓰지 않고 알린다. 원본 시트에 타임라인이 구워 넣은 프레임·애니메이션도 색만 바꿔 옮긴다(`Include Timeline Outputs`, 새 에셋 기본 켬, 저장된 값은 그대로). 그래서 스킨 흐름은 "타임라인을 기본 시트에 굽기 → 그 시트를 원본으로 하는 변형" 이다.
  - 요약에 원본 프레임·애니메이션, 규칙, 원본 텍스처 의존 해시를 넣어, 원본을 다시 굽거나 가져오거나 텍스처만 바뀌어도 자동으로 다시 굽는다. 결과 시트의 굽기 버튼도 변형 에셋을 굽는다. 결과 시트가 자기 원본을 가진 시트이거나, 다른 변형의 결과이거나, 원본으로 돌아오는 순환이면 굽지 않는다.
  - 포함 영역이 있는 규칙은 그 프레임에 맞는 포함 영역이 없으면 그 프레임을 바꾸지 않는다. 규칙마다 프레임에 맞는 영역을 미리 걸러 두고, 허용 오차 0 은 사전 조회로 색을 찾는다. 타임라인 결과를 옮기지 않을 때 그 프레임을 쓰는 다른 애니메이션도 옮기지 않고 경고한다.
  - 인스펙터: 결과 시트 만들기, 원본 팔레트에서 색 뽑기, 16 진수 쌍 붙여 넣기, 원본·결과 나란히 미리보기와 영역 겹쳐 보기, 굽기. 시트 인스펙터에 이 시트를 만든 변형과 이 시트를 원본으로 쓰는 변형을 보여 준다. 상태 계산은 delayCall 하나로 모으고 설정 검사는 Source·Output·프로젝트가 바뀔 때만 하며, 미리보기 프레임 목록·결과 그림·색 칸 툴팁을 캐시하고 닫을 때 텍스처 픽셀 캐시를 비운다.
  - `SpriteSheetRebakeChain`: 시트가 바뀌면 그 시트를 대상으로 하는 타임라인 → 그 시트를 원본으로 쓰는 변형 에셋 순서로 한 번 구운 것 중 낡은 것을 다시 굽는다. 타임라인을 손으로 구워도 그 시트의 변형을 이어서 굽는다. 같은 시트는 줄에서 합치고, 순환 설정은 시트별 처리 횟수 한도에서 멈춘다. 시트 굽기·가져오기, 타임라인·변형 굽기가 이 줄을 쓴다.
  - `SpriteTimelineBaker.IsStale` 은 에셋을 고치지 않는다(복제 에셋은 기록을 버리기 전까지 다시 굽기 필요로 본다). 시트 자동 다시 굽기에서 복제 타임라인 에셋을 건너뛸 때 이유를 경고로 남긴다.
- SpriteAnimation: 시트 하나에 여러 원본 가져오기. `SpriteSheetBakeSettings.extraSources`(`SpriteSheetSource`: 첫 원본과 같은 원본 칸 — 폴더, 파일 목록, GIF·격자, 나눈 텍스처, JSON — 과 원본별 애니메이션 기록)에 원본을 더하면 `SpriteSheetBaker.BakeSources` 가 원본 순서로 한 시트에 합친다. 추가 원본이 없으면 예전 경로 그대로이고 요약 값도 글자까지 같다(빈 항목은 요약에 넣지 않음).
  - JSON 은 JSON 마다의 텍스처를 시트 페이지로 더하고(다시 배치하지 않음), 폴더·파일·GIF·격자는 함께 이 시트의 텍스처에 배치하며(시트 텍스처가 앞, JSON 텍스처가 뒤), 나눈 텍스처는 그 스프라이트를 그대로 쓴다. 피벗·PPU·배치·도트는 시트 공통 설정을 쓴다.
  - 프레임 이름과 원본이 만드는 애니메이션 이름이 원본끼리 겹치면 어느 원본끼리 겹치는지 알리고 굽지 않는다(`SpriteSheetSourceRules`). 태그·슬라이스는 JSON 마다 자기 프레임 번호 기준이고, `importedClips`·`generatedClips` 기록은 원본별이라 한 원본의 태그가 사라져도 다른 원본의 애니메이션은 지우지 않는다(전에 어느 원본이 만들었고 이번에 아무 원본도 만들지 않은 이름만 정리).
  - TexturePacker Multipack: `meta.related_multi_packs` 를 따라가 함께 내보낸 JSON·텍스처를 모두 가져온다(한 장 JSON 시트도 이 경로로 넘어감, 기록 `relatedJsons`). 예전에는 첫 장만 가져왔으므로, 예전에 Multipack JSON 으로 만든 시트는 다시 가져오기(`다시 가져오기`)를 한 번 눌러 나머지 장을 가져온다.
  - 요약에 원본마다의 파일·의존 해시와 JSON 텍스처 해시를 넣고, 시트 변경 기록(`SpriteSheetChangeLog`), 타임라인 창의 시트 다시 굽기(빠진 원본 안내 `FindMissingExtraSource`), 구운 텍스처 제외 규칙이 모든 원본에 적용된다. 추가 원본을 모두 빼고 한 원본 가져오기·다시 읽기로 돌아가면 여러 원본 굽기가 남긴 이 시트의 텍스처(표시 있는 것만)를 지운다. 한 원본 굽기로 돌아갈 때는 페이지 목록의 사용자 JSON 텍스처를 먼저 빼고, 표시 없는 "시트이름_숫자" 텍스처를 예전 시트 텍스처로 인정하는 규칙은 여러 원본·Multipack 기록이 없고 같은 이름의 .json 이나 시트 JSON 이 같은 폴더에 없을 때만 써서 사용자 텍스처를 덮어쓰거나 지우지 않는다(`IsUserTexture`). 비어 있는 추가 원본에 남은 애니메이션 기록은 경고와 함께 비운다. 프레임 이름 충돌은 스프라이트 이름(`/` → `.`) 기준이고, 이름 묶음으로 만들 애니메이션 이름도 충돌 검사에 넣는다.
  - 에디터: 시트 설정에 `추가 원본` 목록(종류별 칸, 순서, 빼기 — 그 원본의 애니메이션도 지울지 물음, 원본별 프레임 수 `sourceFrameCounts`), `JSON 원본 추가...`·`폴더 원본 추가...` 버튼과 끌어다 놓는 칸. Sprite Animation 창에 시트를 연 채 폴더·JSON·나눈 텍스처(또는 JSON·나눈 텍스처 시트에 GIF·이미지)를 놓으면 `이 시트의 원본으로 추가` 를 고를 수 있다(폴더·파일 시트에 GIF·이미지를 놓을 때의 예전 `이 시트에 추가` 는 그대로). `SpriteSheetCreator.AddSource`, `SpriteSheetBaker.RemoveExtraSource`.
- 테스트: `SpriteSheetSwapTests`(SwapSheet 이어 그리기·이벤트 중복 없음·없는 이름 트랙만 끊김·마지막 프레임 이름 찾기, 경과 시간 접기, Update 도중 교체 미루기·미루는 동안 이전 시트 유지·같은 시트 대입으로 취소, 반복 뒤 지연 대기열의 넘어갈 시각 유지), `SpriteColorSwapTests`(프레임 패턴, 영역 판정과 다른 프레임용 포함 영역, 색 바꾸기와 허용 오차, 알파 유지), `SpriteSheetVariantBakeTests`(임시 에셋으로 변형 굽기 배치·색·제외 영역, 타임라인 결과 옮기기와 끄기, 타임라인 다시 굽기·원본 다시 가져오기의 연쇄 다시 굽기), `SpriteSheetSourceRulesTests`(원본끼리 프레임·애니메이션 이름 충돌, 원본별 사라진 이름, Multipack 경로), `SpriteSheetSourcesTests`(임시 에셋으로 두 JSON 합치기, 이름 충돌 오류, 원본별 태그 정리, 빈 추가 원본의 요약 불변, Multipack, JSON 과 폴더 섞기와 원본 빼기, Multipack → 폴더 전환과 추가 JSON 빼기에서 사용자 텍스처 보존).
- SpriteAnimation: Sprite Timeline 창 툴바에 시트 원본을 다시 반영하는 버튼. 원본 종류에 따라 `시트 다시 굽기`(폴더·파일·GIF·격자), `시트 다시 가져오기`(JSON), `시트 다시 읽기`(나눈 텍스처) 이며 Sprite Animation 창과 같은 `SpriteSheetBaker.Bake` 를 불러 동작이 같다(실패 대화 상자, Undo 기록 지우기, 한 번 이상 구운 타임라인 이어서 굽기). 고치던 글자 칸은 먼저 반영한다.
  - 시트 원본이 바뀌었으면 버튼에 ● 와 색을 칠하고 굽기 상태 칸에 "시트 원본이 바뀌었습니다 — 다시 가져오면 이 타임라인도 다시 굽습니다" 를 보인다. 창에 돌아올 때, 이 시트와 관련된 경로가 바뀐 프로젝트 변경 때, 편집 뒤에만 계산한다.
  - 결과(성공 요약 또는 오류, 이 타임라인도 다시 구웠는지, 접을 수 있는 경고)를 굽기 상태 칸에 보이고, 아직 굽지 않았거나 이어서 굽지 못한 타임라인이면 그 자리에 `이 타임라인 굽기` 버튼을 둔다. 원본이 없으면 버튼을 끄고 이유를 도움말로 보인다.
  - 툴바 `⋮` 메뉴: `시트 설정 열기`(Sprite Animation 창을 시트 설정을 펼친 채 엶), `시트 편집 창 열기`. `SpriteAnimationWindow.OpenSettings(sheet)` 를 더했다.
- Desktop: 데스크톱 펫 앱용 창 모듈(`CocoaLib.Desktop`, 네임스페이스 `Cocoa.Lib.Desktop`). 실제 창 제어는 Windows 플레이어에서만 하고 에디터와 다른 플랫폼은 아무 것도 하지 않는 호스트로 돈다.
  - `DesktopWindow`: 테두리 없는 투명 창(DWM BlurBehind 빈 영역 또는 ExtendFrame -1, `WS_EX_LAYERED`), 항상 위(다른 창이 전경이 될 때 다시 주장), 작업 표시줄·Alt+Tab 숨김(트레이가 있을 때만), 창 불투명도. 최소화 복원·포커스 복귀·DWM 합성 재개·창 핸들 재획득·끌기 종료·크기 변경 뒤에 다시 적용한다. 중복 인스턴스는 스스로 끄고, 씬 유지(`DontDestroyOnLoad`)는 선택이다.
  - 창 모드: 캐릭터 크기 창이 움직이는 `CharacterWindow`, 모니터·가상 데스크톱을 덮고 대상 Transform 이 움직이는 `Overlay`(모니터 구성 변경을 따라감, 셸 전체 화면 감지를 피해 아래 1 픽셀 비움). 끌기·클릭 통과 코드는 두 모드가 같다.
  - 클릭 통과: 커서 이동 또는 0.15 초마다 히트 테스터에 묻고 바뀔 때만 `WS_EX_TRANSPARENT` 를 쓴다. 끌기·정지·최소화 중에는 멈추고, 다른 창에서 끄는 중에는 상태를 유지한다. `PixelAlphaHitTester`(필요한 프레임 끝에만 화면 복사 + `AsyncGPUReadback` 1 픽셀, Built-in·URP 공통), `Collider2DHitTester`, `UiRaycastHitTester`·`DesktopClickThroughBlocker`(`CocoaLib.Desktop.UI`, uGUI 있을 때), `IDesktopHitTester`/`DesktopHitTesterBehaviour` 계약(Hit·Miss·Pending).
  - 끌기: `DesktopDragHandle`(누른 곳이 Hit 이고 이 창이 커서 아래이며 렌더러 경계 안일 때, 문턱을 넘으면 끌기·아니면 `Clicked`)과 `BeginDrag`/`EndDrag`. 화면 가장자리와 작업 영역에 배율에 맞춘 거리로 붙고 가상 데스크톱 안으로 제한하며, 놓았을 때 보이지 않으면 되돌린다.
  - 위치 기억: 모니터 배치(사각형·DPI) 키와 모드별로 기억하고, 보이지 않는 위치는 보이는 모니터나 주 모니터 아래 가운데로 옮긴다(`DesktopPlacement` 순수 계산).
  - `DesktopTray`: 전용 메시지 스레드의 트레이 아이콘과 메뉴(`AddItem`, `AddSeparator`, `AddSubmenu`, 체크·활성 함수), 클릭은 메인 스레드에서 실행. 내장 항목(항상 위, 작업 표시줄에 표시, 클릭 통과, 불투명도 단계, 위치 초기화, Windows 시작 시 실행, 종료)과 바꿀 수 있는 한국어 문구. 실행 파일 아이콘 또는 지정한 .ico, 탐색기 재시작 때 재등록, 종료 때 정리.
  - `DesktopStartup`: HKCU Run 키 자동 실행(advapi32 직접 호출), 값 이름·인자·명령 지정, 시작 때 설정에 맞춰 다시 씀.
  - `DesktopSpace`: 데스크톱 픽셀·화면·월드 변환, 모니터 목록, 작업 영역의 월드 사각형(작업 표시줄 위쪽).
  - `DesktopWindowSettings`: 모드, 항상 위, 작업 표시줄 숨김, 불투명도, 클릭 통과, 자동 실행, 붙이기, 위치 기록을 전용 `SaveManager`(PlayerPrefs 접두사 `Cocoa.Lib.Desktop.`)에 저장하고 `SettingsChanged` 로 알린다.
  - 에디터: 에디터 창은 건드리지 않고 게임 뷰를 창으로 보는 모의 모드(판정 오버레이, 모의 작업 표시줄, 작업 영역 기즈모, 인스펙터에서 트레이 메뉴 눌러 보기). `Cocoa > Lib > Desktop > 프로젝트 설정 점검`(DXGI 플립 모델, 창 모드, 백그라운드 실행, D3D11, 카메라 알파, URP HDR·알파 처리 등을 점검하고 고침, 인스펙터에도 표시), `GameObject > Cocoa > Lib > Desktop Pet Setup`(DesktopWindow, 카메라, 캐릭터 자리 표시자, 실행 취소 지원).
  - 테스트: `DesktopPlacementTests`(가장자리 붙이기, 배율, 영역 안으로, 복원 위치, 배치 키, 위치 기록).
  - 클릭 통과 안전장치: 활성 히트 테스터가 없으면 창이 클릭을 받는 상태로 두고 한 번 경고한다(UI 테스터는 EventSystem 이 없으면 빠짐). 컴포넌트가 꺼지면 끌기를 끝내고 클릭을 받는 상태로 두며, 켜지면 다시 판정한다. 주 버튼이 눌린 동안에는 어느 쪽으로도 상태를 바꾸지 않는다. 창 핸들을 다시 찾거나 스타일을 다시 쓴 뒤 운영체제의 클릭 통과 비트를 내부 상태에 맞춘다.
  - `PixelAlphaHitTester` 는 커서 둘레 9×9 블록을 읽고, 도착 3 프레임 안에 커서가 블록 안이면 그 픽셀 값으로 답해 커서가 계속 움직여도 판정이 나온다. 읽기 요청에 번호를 붙여 10 프레임 안에 돌아오지 않거나 껐다 켜면 버리고 다시 복사한다. 동기 대체 경로(ReadPixels)는 뒤집지 않는다. 읽는 동안 커서가 블록 밖으로 나가면 그 요청을 버리고 다음 프레임에 새로 복사한다. 에디터 판정 오버레이는 지금 커서와 마지막 판정 지점 둘레(읽는 블록 + 여유)에 아무 것도 그리지 않아 판정에 섞이지 않는다.
  - Overlay 모드 판정 최소 간격 기본 0.05 초(`Overlay Min Evaluate Interval`, 판정마다 모니터 크기 화면을 GPU 에서 복사하는 비용 때문).
  - 트레이 내장 항목 `클릭 통과`(토글)와 `위치 초기화`(`ResetPosition`: 창 또는 Overlay 기억 대상을 주 모니터 기본 자리로) 추가. 문구를 비우면 빠진다. 트레이 아이콘 등록이 실패하면 2 초 간격 10 번 다시 시도하고, 끝내 실패하면 작업 표시줄 버튼을 다시 보이게 한다. 이전 메시지 스레드가 정리 중이라 새로 시작하지 못하면 같게 처리하고 2 초마다 다시 시작한다. 트레이 클릭은 숨은 `DesktopTrayPump` 가 처리해 `DesktopWindow` 를 꺼도 메뉴가 동작한다.
  - 실제 창을 다룰 때 `Application.runInBackground` 를 실행 중 강제로 켠다(wpc 와 같음).
  - 끌어 놓은 자리가 어느 모니터와도 겹치지 않으면 가장 가까운 모니터 작업 영역 안으로 밀어 넣는다(`DesktopPlacement.ResolveVisible`). CharacterWindow 의 `Content Bounds` 를 지정하면 창 대신 캐릭터 렌더러 경계로 붙이고 제한한다.
  - Overlay 위치 기록 대상(`RememberedOverlayTarget`): `Overlay Drag Target`, 없으면 마지막으로 끈 대상, 그것도 없으면 씬의 첫 `DesktopDragHandle` 대상.
  - 자동 실행: 저장본을 실제로 읽었을 때만 설정대로 레지스트리를 맞추고, 저장을 켰는데 저장본이 전혀 없는 첫 실행이면 인스펙터 기본값이 켬일 때만 등록한다. 그 밖에는 레지스트리 상태를 설정으로 읽는다(기본값으로 지우지 않음). 쓰기에 실패하면 설정을 바꾸지 않는다. 마지막으로 쓴 값 이름(`startupValueName`)을 기억해 제품 이름이 바뀌면 예전 값을 지운다(`DesktopStartup.RemoveValue`).
  - 저장본의 enum 값을 `Enum.IsDefined` 로 바로잡는다. `DesktopSettingsStore` 는 `IDisposable` 이고 직접 만든 `SaveManager` 만 종료 때 저장 후 정리한다. 초기화 전 `Set*` 호출은 경고 후 무시한다.
  - 프로젝트 설정 점검: `모두 고치기` 를 `필수 항목 고치기` 로 바꿔 확인 없이 고칠 수 있는 필수 항목만 고친다. 그래픽 API 변경은 에디터 재시작 가능성을 알리고 확인을 받으며, 권장 항목은 하나씩 고친다. Windows x86 그래픽 API 는 x86 빌드 지원이 설치돼 있을 때만 권장 항목으로 점검한다.
  - Desktop Pet Setup: DesktopWindow 에 이미 지정된 카메라·끌기 대상을 덮어쓰지 않고, 원근 카메라를 직교로 바꾸기 전에 묻는다.
  - 트레이 메시지 스레드: 준비 이벤트를 스레드가 늦게 Set 해도 안전하고, 종료 대기가 시간 초과되면 이전 스레드가 끝날 때까지 새 스레드를 만들지 않는다. `NOTIFYICONDATA` 의 GUID 를 uint 네 개로 바꿔 x86 크기(956)도 맞춘다.
- 테스트: `Tests/Editor/CocoaLib.Editor.Tests.asmdef`(Editor 전용, `UNITY_INCLUDE_TESTS`)와 JSON 다시 가져오기 EditMode 테스트(`SpriteSheetImporterTests`). 패키지로 설치한 프로젝트에서는 `manifest.json` 의 `testables` 에 `com.cocoa.lib` 을 넣어야 Test Runner 에 보인다(README 설치 절에 안내).

### Changed
- SpriteAnimation: `SpriteSheetVariantAsset.IncludeTimelineOutputs` 의 기본값을 켬으로 바꿨다. 새 변형 에셋은 원본 시트에 타임라인이 구워 넣은 프레임·애니메이션도 색만 바꿔 옮겨, 스킨 흐름이 "타임라인을 기본 시트에 굽기 → 그 시트를 원본으로 하는 변형" 이 된다. 이미 저장된 에셋의 값(false 포함)은 그대로 읽는다.

### Removed
- SpriteAnimation: 타임라인 스킨 쌍(`SpriteTimelineAsset.Skins`, `SpriteTimelineSkin`, `SpriteTimelineBakeTarget`, 인스펙터·타임라인 창의 스킨 쌍 목록, `BakeAll`/`BakeSkin`/`AddSkin`, 텍스처 표시 `#쌍id`·스프라이트 이름 `@쌍id:` 규칙). 타임라인 굽기와 요약 값은 0.12.0 과 같다. 저장된 스킨 쌍 필드는 Unity 가 무시하므로 로드 오류는 없고, 따로 옮겨 주는 코드는 없다. 스킨 쌍을 썼다면:
  - 남은 "cocoalib.timeline:…#id" 표시 텍스처(타임라인 에셋 옆 "에셋이름_스킨이름_0.png")는 지워도 된다. 타임라인 에셋 안의 "@id:" 스프라이트는 다음 기본 굽기에서 지워진다.
  - 기존 변형 에셋은 `Include Timeline Outputs` 를 켜고 다시 굽는다(타임라인 결과를 색만 바꿔 옮김).
  - 스킨 결과 시트에 남은 빈 프레임·애니메이션(예전 스킨 쌍 결과 이름)은 시트 편집 창에서 지운다. 지우지 않으면 변형 굽기가 같은 이름을 남의 것으로 보고 덮어쓰지 않는다.

### Fixed
- SpriteAnimation: JSON 다시 가져오기에서 태그 이름을 바꾸거나 지우면 예전 태그의 빈 애니메이션이 남아, 같은 이름의 타임라인 굽기가 계속 실패하던 문제. 가져오기가 만든 애니메이션 이름을 굽기 설정의 `importedClips` 에 남기고(요약 값에는 넣지 않아 기존 시트가 다시 가져오기 필요로 바뀌지 않음), JSON 에서 사라진 이름의 애니메이션을 지우며 경고한다. 직접 만든 애니메이션과 타임라인이 소유한 애니메이션은 남긴다. 가져오기가 실패하면 기록을 바꾸지 않는다. 같은 이름의 애니메이션이 여러 개면 지우지 않고 알린다. 프레임을 못 만들어 건너뛴 태그도 전에 가져온 이름이면 계속 기록한다.
  - 기록을 쓰기 전에 가져온 예전 시트는 처음 다시 가져올 때 한 번만(`importedClipsTracked`, 요약 값에 넣지 않음) 정리한다. 대상은 태그에 없고 타임라인 소유도 아니며 이번 가져오기 전에 이미 모든 칸의 프레임이 시트에 없던 애니메이션이다(이번에 프레임 이름이 바뀌어 비게 된 것은 남김).
  - 태그 이름이 이 시트의 타임라인 에셋에 있는 타임라인 이름과 같으면(굽기 전이어도) 가져오기에서 경고한다.
  - 타임라인 굽기의 이름 충돌 메시지를 원인별로 나눴다(JSON 태그 또는 이름 묶음과 같은 이름, 칸이 모두 사라진 빈 애니메이션, 그 밖).
  - 타임라인 에셋 목록 캐시가 변경 알림 전에도 맞도록, 검색 결과 수가 달라지면 다시 만든다.

## [0.12.0] - 2026-12-13

### Added
- SpriteAnimation: 타임라인 합성(블렌딩). `SpriteTimelineAsset` 하나에 시트 하나의 타임라인을 여러 개 담고, 레이어로 겹친 애니메이션·프레임을 구워 같은 시트에 평범한 프레임과 애니메이션으로 넣는다. 재생 코드는 바뀌지 않는다.
  - 블록: 애니메이션 또는 프레임, 시작·길이(ms), 애니메이션 시작 위치, 길 때의 동작(애니메이션 설정 따르기·반복·마지막 칸 유지), 픽셀 위치, 기준점 맞춤(아래 레이어의 같은 이름 기준점에 겹치게).
  - 굽기: 구간마다 정수 좌표로 겹치고(알파 255 교체, 0 건너뜀, 그 사이 정수 반올림 over), 투명 가장자리를 잘라 내고, 같은 그림은 한 번만 넣는다. 레이어 하나를 그대로 쓰는 구간은 원래 프레임을 쓴다. 칸 이벤트를 옮기고 FPS 는 가장 흔한 칸 길이로 정한다.
  - `Cocoa > Lib > Sprite Timeline` 창: 타임라인 목록과 굽기, 굽기와 같은 배치 계산을 쓰는 미리보기(정수 배율, 피벗·기준점 표시, 재생), 눈금자·레이어·블록 편집(끌어 옮기기·길이 바꾸기, 10 ms·블록 끝·재료 칸 경계에 붙기, Alt 로 끄기), 블록 설정 패널. 모든 편집은 Undo 된다.
  - 이 에셋이 만들지 않은 같은 이름의 애니메이션·프레임은 덮어쓰지 않는다. 소유는 이름과 함께 결과를 넣은 시트와 에셋 GUID 로 확인해, 에셋을 복제하거나 대상 시트를 바꿔도 남의 이름을 자기 것으로 보지 않는다. 시트를 바꾸면 이전 시트의 결과를 지울지 묻는다.
  - 타임라인 하나가 실패해도(이름 충돌 등) 그 타임라인의 예전 결과를 남기고 나머지를 굽는다. 블록이 없는 타임라인은 경고와 함께 건너뛴다.
  - 구운 텍스처는 임포터 userData 의 표시로 소유를 확인하고, 표시가 없는 파일은 덮어쓰거나 지우지 않는다. 에셋 이름·위치가 바뀌면 텍스처도 새 경로로 옮기고, 내용이 같으면 다시 쓰지 않는다. 굽기 뒤에는 에셋과 시트의 Undo 기록을 지운다.
  - 피벗이 소수인 프레임도 구운 그림이 같은 소수를 가져 원래 프레임과 어긋나지 않는다. 반올림으로 길이 0 이 된 마지막 칸의 이벤트도 바퀴가 끝날 때 옮긴다.
- SpriteAnimation: 문서 없이 쓰는 시트 만들기. `Sprite Animation` 창에 이미지 폴더, PNG 여러 장, GIF(여러 개), Aseprite/TexturePacker JSON, 격자 시트 PNG 를 끌어다 놓으면(Project 창 또는 탐색기·Finder) 종류를 알아내고, 만들기 패널(종류 바꾸기, 이름, Assets 안 저장 폴더, 도트, 피벗, PPU 와 "키 1 유닛" 제안, 파일마다 애니메이션 이름·반복·FPS·격자)에서 `만들기` 로 시트를 굽고 첫 애니메이션을 재생한다. 오류는 패널 안에 보인다. 놓을 수 없는 끌기는 거절하고 이유를 보여 준다. 시트 목록의 `+ 새 시트` 와 시트가 없을 때의 안내 화면.
  - 프로젝트 밖 파일은 고른 폴더(기본 `Assets/Art/SpriteSheets/이름/`)로 복사한다. JSON 은 늘 새 하위 폴더에 텍스처와 함께 복사하고, 텍스처가 없으면 복사한 것을 지우고 멈춘다. 만들기가 실패하면 이번에 만든 시트·텍스처·폴더를 지우고, 만들기를 취소하면 복사한 파일도 지운다.
  - 작은 그림(긴 변 256 픽셀 이하)은 도트가 켜진 채 시작한다. GIF 요약은 경로와 수정 시각별로 캐시한다. 직접 고친 시트 이름은 종류를 바꿔도 남는다.
- SpriteAnimation: 한 시트에 GIF·격자 시트 여러 개. 굽기 설정의 `images`(`SpriteSheetImageSource`: 경로, 애니메이션 이름, 반복, FPS, 격자, 마지막으로 만든 이름) 목록으로 파일마다 애니메이션 하나를 만든다. 폴더·파일 목록 시트에도 더할 수 있고, 모든 원본을 모아 한 번에 배치한다. 시트가 열린 창에 GIF·이미지를 놓으면 `이 시트에 추가` / `새 시트 만들기` 를 고르고, `시트 설정` 과 인스펙터의 `GIF·이미지 추가` 버튼·끌어다 놓는 칸으로 더한 뒤 바로 다시 굽는다. 목록에서 빼기·순서 바꾸기.
  - 애니메이션 이름이 원본끼리 겹치거나, 프레임 이름이 폴더 프레임과 겹치거나, 다른 곳에서 만든 애니메이션과 겹치면 굽지 않고 이유를 보여 준다.
  - 애니메이션 이름을 바꾸면 다음 굽기에서 애니메이션·프레임·스프라이트 이름을 제자리에서 바꿔 이벤트, 기준점, 목록 위치, 스프라이트 참조를 지킨다. 시트 설정이 미리 경고하고, 씬 오브젝트·타임라인·코드의 이름은 직접 고치도록 알린다.
- SpriteAnimation: 외부 도구 없는 GIF 가져오기(`GifDecoder`). GIF87a/89a, 전역·지역 색상표, 인터레이스, LZW(코드 길이 증가, Clear·End, 표가 찬 뒤 늦은 Clear), 지연(20 ms 보다 짧으면 브라우저처럼 100 ms), 투명색, 처리 방법 0~3, 화면보다 작은 프레임 합성, Netscape 반복 확장을 처리한다. 프레임마다 "애니메이션_00" 프레임을 만들고 지연으로 FPS·칸 길이를 정한다(같은 위치 칸의 이벤트 유지). `Create > Cocoa > Lib > Sprite Sheet from GIF` 메뉴(여러 GIF 를 고르면 한 시트).
- SpriteAnimation: 격자 시트 PNG 자르기(`SpriteGridSlicer`). 칸 크기 또는 열·행 수, 여백, 간격, 빈 칸 건너뛰기. 칸 번호는 왼쪽 위부터 센다. 원본 크기와 읽은 크기가 다르면(임포트 Max Size 에 줄어듦) 굽지 않는다.
- SpriteAnimation: 굽기 설정에 `sourceFiles`(고른 이미지 목록), `images`(GIF·격자 목록), `pixelArt` 를 더했다. 도트를 켜면 Point 필터, 가장자리 자르기, 여백 2·늘리기 1 로 굽고, 압축은 새 텍스처와 도트 토글을 바꾼 순간에만 끈다(그 뒤 사용자가 바꾼 압축은 유지).
- SpriteAnimation: 시트가 구운 텍스처 임포터에 `cocoalib.sheet:시트GUID` 표시를 남긴다. 폴더·파일 목록·이미지 원본은 시트나 타임라인 표시가 있는 텍스처를 원본으로 쓰지 않아, 원본 폴더 안에 시트를 저장해도 결과가 섞이지 않는다.
- SpriteAnimation: 창 안의 `시트 설정`(접기)에서 원본과 굽기 설정을 고치고 다시 굽는다. 다시 굽기 필요 표시를 함께 보여 주며, 시트 인스펙터와 같은 코드(`SpriteSheetSettingsGui`)를 쓴다. 설정 칸 이름은 한국어로 통일했다.
- SpriteAnimation: 기준점 편집에 `이 기준점을 모든 칸에 복사`(시트의 모든 프레임), `선택한 애니메이션의 모든 칸에 복사` (Undo 가능).
- SpriteAnimation: 씬 배치. `씬에 배치` 는 Scene 뷰 가운데에 `SpriteSheetAnimator` 오브젝트를 만들고 "Play 모드에서 재생됩니다" 를 알린다. `UI 에 배치` 는 Canvas 아래에 `SpriteSheetGraphic` 오브젝트를 만든다. 시트·자동 재생 애니메이션·반복을 채우고 Undo 가 되며 도트 시트는 픽셀 격자에 맞춘다. 시트 목록·애니메이션 목록의 줄이나 Project 창의 시트를 Scene·Hierarchy 로 끌어도 만든다(Hierarchy 는 놓은 형제 순서, 프리팹 편집 중 Scene 은 놓은 월드 위치를 지킴). 창에서 끈 시트는 Project 창에 놓을 수 없다.
- SpriteAnimation: 타임라인 창의 재료 목록(검색, 애니메이션 길이, 프레임 그림, 마우스 올림 표시). 레이어 줄로 끌어다 놓으면 놓은 시각(블록 끌기와 같은 붙기 규칙, 붙을 시각은 끌기 시작 때 한 번 계산)에 블록을 만들고, 레이어 아래 빈 곳이면 새 레이어를 만들며, 두 번 클릭하면 재생 위치에 놓는다. 블록이 없을 때 사용법, 목록이 비었거나 찾는 이름이 없으면 "같은 시트의 애니메이션만" 안내와 시트 열기 버튼, 타임라인을 고르지 않았을 때 안내.
- SpriteAnimation: 타임라인 블록 설정에서 아래 레이어와 같은 이름의 기준점이 있으면 `기준점 맞춤: 이름` 을, 없으면 그대로 겹치는 규칙과 그 프레임을 Sprite Animation 창에서 여는 `기준점 만들기` 버튼을 보여 준다. 구운 타임라인을 `씬에 배치` 하는 버튼.
- SpriteAnimation: 타임라인 블록 여러 개 고르기. 빈 트랙을 누르고 끌면 반투명 사각형에 걸린 블록을 레이어를 넘어 고르고(꺼진 레이어 포함, 가장자리에서 자동 스크롤), Shift·Ctrl/Cmd 는 더하기, Windows 의 Ctrl 은 뒤집기다. 끌지 않고 누르면 예전처럼 그 레이어만 고른다. Shift·Ctrl/Cmd 를 누르면 블록 위(줄 전체를 덮는 블록 포함)에서 시작해도 사각형으로 고른다. Shift·Ctrl/Cmd 클릭으로 블록을 더하거나 빼고, Ctrl/Cmd+A 로 전체, Esc 로 비운다. 고른 블록은 밝게, 주 블록은 노란 두꺼운 테두리로 보인다. 고른 블록 하나를 끌면 모두 같은 시간만큼(끄는 블록의 끝이 고르지 않은 블록에 붙음, Alt 로 끄기, 0 ms 앞으로 가지 않음), 모든 대상 레이어가 있으면 같은 레이어 차이만큼 옮긴다. 양 끝 끌기는 그 블록 하나만 바꾼다. Delete·복제(Ctrl/Cmd+D, 고른 범위 바로 뒤 같은 레이어, 복제본을 고름)·우클릭의 왼쪽 정렬·붙여 놓기(레이어마다 시작 순서로 이어 붙임)는 고른 블록 모두에 Undo 한 번으로 적용된다. 오른쪽 패널은 `블록 N개 선택` 으로 시작 이동, 위치, 기준점 맞춤, 반복을 함께 바꾼다(값이 다르면 —). 선택은 창에 저장되어 도메인 리로드 뒤에도 남고 Undo·삭제·레이어 순서 바꾸기 뒤에 맞춘다.
- SpriteAnimation: 타임라인 창에 에셋이 없으면 시트를 골라 바로 타임라인 에셋을 만든다. Sprite Animation 창의 `이 시트로 타임라인 만들기` 는 고른 애니메이션을 바닥 레이어에 깐 `애니메이션_mix` 타임라인을 미리 넣는다(그 애니메이션이 반복하지 않으면 반복 끔).
- SpriteAnimation: 이미 나눈 스프라이트 그대로 쓰기(`slicedTexture`). Sprite Mode = Multiple 로 나눈 텍스처는 만들기 패널에서 이 종류가 기본이고(격자 시트로 바꿀 수 있음, 스프라이트 수와 미리보기 줄 표시), 굽지 않고 텍스처의 스프라이트를 그대로 프레임으로 쓴다(이름 순, Sprite Editor 피벗, 같은 스프라이트 참조). 기본 애니메이션은 이름 끝 숫자 묶음, FPS 10, 반복이다. `다시 읽기` 는 지금 스프라이트로 프레임 목록을 다시 만들고 기준점·애니메이션·타임라인 프레임을 남기며 더해지고 빠진 프레임을 알린다. 텍스처 의존 해시(나누기 포함)로 다시 읽기 필요를 판단한다. 도트를 켜면 만들 때나 토글을 바꾼 뒤 다시 읽을 때만 원본 텍스처의 필터·압축·밉맵을 바꾸고(나누기는 그대로) 패널이 미리 알린다. 처음 바꿀 때 원래 값을 남겨, 도트를 끄거나 만들기가 실패하면 그 값으로 되돌린다. 메뉴로 만들 때는 도트를 끈 채 만든다. 나눈 텍스처 둘 이상을 함께 놓으면 한 장씩 만들라고 알린다. 시트 설정의 `Sprite Editor 열기`, 메뉴 `Create > Cocoa > Lib > Sprite Sheet from Sliced Texture`. 원본 텍스처에는 구운 텍스처 표시를 남기지 않고 `Pages` 에도 넣지 않는다. 시트의 프레임 판단이 "시트의 하위 에셋 또는 텍스처의 스프라이트" 를 시트 프레임으로 보아, 다시 굽거나 읽어도 타임라인이 만든 프레임만 바깥 프레임으로 남는다.
- SpriteAnimation: 프레임 넘겨 보기. Sprite Animation 창의 프레임 격자를 누른 뒤 ← → (↑ ↓ 는 한 줄, Home·End 는 처음·끝, 되감기 없음)로 고른 프레임을 옮기고 Shift 로 범위를 늘린다(Shift 클릭과 같음). 격자는 고른 프레임이 보이게 스크롤된다. 고르는 동안 아래 미리보기는 그 프레임을 시트 전체 기준 같은 배율로 크게 보여 주고(피벗·기준점 표시, 애니메이션 재생은 멈춤) "프레임: 이름 (8/18)" 을 표시한다. 여러 개를 고르면 "선택 N개: 처음 ~ 끝" 과 `선택 범위 재생`(Space)으로 그 범위를 격자 순서로 반복 재생한다. 애니메이션을 고르거나 재생을 누르면 애니메이션 보기로 돌아간다. 칸 목록도 ↑ ↓ 로 칸을 옮기며 그 칸 시작 시각에 멈춰 보여 준다. 격자 위에 사용법 한 줄을 보여 준다.
- SpriteAnimation: 원본을 목록에서 빼면 다음 굽기에서 그 파일로 만든 애니메이션도 지운다(굽기 기록 `generatedClips` 에 있고 타임라인이 만들지 않은 것만). 빼기 전에 확인한다. 이름을 바꿀 때는 예전 애니메이션이 가리키던 프레임만 바꾸고, 새 이름이 이미 있으면 예전 애니메이션을 정리하고 경고한다.
- SpriteAnimation: `이 시트에 추가` 가 굽기에 실패하면 방금 더한 원본을 빼고 복사한 파일을 지운 뒤 시트 설정 안에 이유를 보여 준다. 기준점 복사는 그 기준점이 없는 칸만 채우고, `덮어쓰기...` 는 바꿀 개수를 묻는다.
- `SpriteTimelineAsset.InvalidateCaches()`. 창들이 Undo 와 시트 바꾸기 뒤에 소유 이름 캐시를 비운다.

### Changed
- 시트 텍스처는 이 시트의 표시가 있을 때(표시 없는 예전 텍스처는 시트 목록에 있을 때)만 덮어쓰거나 지운다. 이름 규칙만 맞는 다른 파일은 그대로 두고 다른 이름에 쓴 뒤 알린다. 도트 값이 마지막으로 압축에 반영한 값과 다르면 굽기 뒤 압축을 한 번 맞춘다. 밖에서 복사한 JSON 의 `meta.image` 는 같은 하위 폴더의 텍스처를 가리키도록 고친다.
- 시트 굽기와 JSON 가져오기가 다른 에셋(타임라인)이 넣은 프레임을 지우지 않고 뒤에 남기며, 성공한 뒤 그 시트를 대상으로 하는 타임라인 중 한 번 이상 구웠고 다시 구워야 하는 것을 자동으로 굽는다(서로의 결과를 재료로 쓰면 몇 번 되풀이). 폴더 굽기는 타임라인이 구운 텍스처를 원본으로 보지 않는다.
- JSON 가져오기의 FPS 결정: 가장 짧은 칸이 가장 흔한 칸 길이의 1/100 보다 짧으면 모든 칸 길이의 최대공약수를 1 칸으로 써, 재생 시 짧은 칸이 늘어나지 않는다. 태그가 타임라인이 만든 같은 이름의 애니메이션에 적용되면 칸 이벤트를 물려받지 않고 새로 만든다.
- 시트 인스펙터가 설정 칸을 고칠 때 원본 폴더를 다시 훑지 않고, 프로젝트 변경을 모아 한 번만 다시 계산한다.
- `SpriteSheetBaker` 의 원본 읽기를 폴더·파일 목록과 GIF·격자 이미지 목록으로 나눠 모아 굽는다. 폴더 시트는 프레임 이름과 결과가 예전과 같고, 굽기 요약 값은 새 설정 칸이 기본값이면 예전과 글자까지 같아 기존 시트와 그 시트를 쓰는 타임라인이 다시 굽기 필요로 바뀌지 않는다.
- Sprite Animation 창 툴바의 `폴더에서 새 시트`, `JSON 가져오기` 를 `+ 새 시트`(끌어다 놓기 안내)로 바꾸고, `굽기 설정`(인스펙터로 이동)을 창 안의 `시트 설정` 토글로 바꿨다. 시트·애니메이션 목록 줄은 누르는 즉시 고르고 끌면 씬 배치용으로 끌린다. 미리보기 아래 막대는 "재생 위치 막대" 로 부른다(Sprite Timeline 창과 구분).
- SpriteAnimation 편집 도구 성능(결과와 굽기 요약 값은 같음): GIF 요약은 이미지 데이터를 풀지 않고 읽고, GIF 굽기는 프레임마다 바로 잘라 내 모든 프레임을 한꺼번에 들고 있지 않는다. 읽어 잘라 낸 원본(파일·GIF·격자)은 경로·의존 해시·자르기 설정별로 세션 동안 남겨 `GIF·이미지 추가` 가 나머지를 다시 풀지 않는다. 시트 텍스처는 내용이 같으면 쓰지도 다시 임포트하지도 않는다(타임라인과 같은 코드). 창에 끄는 동안 놓을 수 있는지는 끌기마다 한 번만 판단하고, 밖 파일 복사 뒤에는 복사한 경로만 임포트한다. 프로젝트가 바뀌면 바뀐 경로와 관련된 시트만 다시 굽기 필요를 다시 계산한다. 시트 설정의 숫자 칸(배치 설정, PPU, 격자, FPS)은 입력을 마칠 때 반영하고, 파일 목록이 30 장보다 길면 스크롤 안에서 보이는 줄만 그린다. 타임라인 재료 목록은 마우스를 올린 줄이 바뀔 때만 다시 그린다.
- 새 타임라인 에셋(메뉴, 인스펙터, 창)에 레이어 하나와 애니메이션 블록 하나가 든 타임라인이 미리 들어간다. 타임라인 창의 왼쪽 패널은 위(타임라인 목록·굽기)와 아래(재료 목록)로 나뉜다.

## [0.11.0] - 2026-12-12

### Added
- 선택 모듈 `CocoaLib.Localization` (`com.unity.localization` 1.5 이상 설치 시). Unity Localization 위에서 초기화, 언어 결정과 전환, 진행률, 문자열 조회를 `Localizer` 한곳에서 다룬다. UniTask 가 있으면 UniTask, 없으면 Task 를 반환한다.
  - 조회 모드 두 가지를 정의 기호 `COCOALIB_LOCALIZATION_PRELOAD` 로 고르고, 켜진 모드의 함수만 컴파일된다. 미리 캐싱은 `Get`/`TryGet`/`Format`/`Contains` 가 동기이고 일반 항목 조회에 할당이 없다. 필요할 때 조회(기본)는 `GetAsync`/`FormatAsync` 이며 일반 문자열과 없는 키를 현재 언어 동안 캐시하고, 같은 키의 동시 조회를 하나로 합친다. 메뉴 `Cocoa > Lib > Localization > 조회 모드` 에서 모든 빌드 대상의 기호를 한 번에 바꾼다.
  - `InitializeAsync`: 저장된 선택 → 기기 언어 → `FallbackCode` → 첫 Locale 순서로 시작 언어를 정하고, 단계별 진행률(`LocalizationProgress`, `IProgress` 또는 `Progress` 속성)을 보고한다. 실패해도 마지막 보고는 (Ready, 1) 이다.
  - `SetLanguageAsync`: 한 번에 하나씩 실행하고 마지막 요청을 우선한다. 새 언어 데이터를 모두 만든 뒤 참조 하나로 바꿔, 전환 도중의 조회는 이전 언어의 완전한 데이터를 본다.
  - `ILanguagePreparer`: 폰트 같은 언어별 리소스를 전환 전에 준비하고, 실패하면 전환을 취소한다.
  - `LanguageMatcher`: SystemLanguage → 언어 코드, BCP 47 정규화(zh-CN → zh-Hans, no → nb 등), 같은 언어·문자 체계 우선의 지역 변형 매칭.
  - (TableReference, TableEntryReference) 조회 오버로드로 `LocalizedString` 필드의 참조를 그대로 쓴다.
  - 도메인 리로드를 끈 에디터에서 이전 플레이의 비동기 흐름이 새 플레이의 상태를 건드리지 않는다.
- `CocoaLib.Localization.UI` (uGUI 2.0 이상 추가 설치 시).
  - `AutoLocalizedText`, `AutoLocalizedDropdown`: 인스펙터에서 고른 `LocalizedString` 을 TMP 글자와 드롭다운에 채우고 언어가 바뀌면 다시 채운다. 공개 정적 이벤트 대신 O(1) 등록·해제되는 내부 목록으로 알림을 받는다.
  - `LanguageDropdown`: 사용 가능한 언어를 그 언어 이름으로 보여 주고 바로 전환하며, 실패하면 선택을 되돌린다.
  - `LocalizedFonts`, `AutoLocalizedFont`, `LocalizedFontSettings`, `FontGroup`: 언어마다 다른 TMP 폰트와 스타일 머티리얼을 지금 언어의 것만 메모리에 두고 바꿔 끼운다. 새 폰트는 전환 준비 단계에서 읽어 글자와 같은 프레임에 적용하고, 이전 폰트는 참조를 정리한 뒤 놓는다. 로더는 `ResourcesFontGroupLoader` 와 `AddressablesFontGroupLoader`(권장).
- `CocoaLib.Localization.Editor`: `[LocalizationTable]` 이 붙은 마스터 테이블을 임포트 시 String Table Collection 으로 자동 동기화한다. 기존 키 ID 를 유지하고, 빈 데이터·중복 키·컴파일 전의 옛 enum·테이블 간 키 중복이 보이면 그 컬렉션을 바꾸지 않으며, 대량 삭제는 멈추거나 확인을 받는다. 메뉴 `Cocoa > Lib > Localization > 테이블 → String Table 동기화 (전체)`, 테이블 인스펙터와 Assets 메뉴의 `String Table 동기화`.
- MasterTable: `LocalizationTableAttribute`, Table Generator 설정의 Localization Sheets(등록한 시트의 생성 코드에 특성을 자동으로 붙임), 키 이름 지문(에디터 전용, `.meta` 에 기록).
- MasterTable: `MasterTableBase.Warmup()`/`MasterTableSO.Warmup()` 으로 키 조회 캐시를 로딩 시점에 미리 만들고, `MasterTableSO.GetEnumerator()` 로 박싱 없이 foreach 한다.
- Reddot: `ReddotManager.BeginBatch()` 로 많은 변경을 묶어 바뀐 레드닷마다 한 번만 알리고, `Key`/`On`/`Off`/`SetCount`/`GetCount`/`IsOn` 의 int/long 오버로드와 `ReddotBadge.SetId(int/long)` 로 박싱 없이 ID 를 붙인다.
- Scheduler: `RegisterIntervalWithState`, `RegisterOverDurationWithState`, `ScheduleOnceWithState` 와 각 `...ForWithState` 버전. 상태를 박싱 없이 넘겨 클로저 할당을 없앤다.
- Factory: `IInitialize<TParam>` 과 `CreateWith<TParam>`.
- Save: `PlayerPrefsSaveStorage(string keyPrefix)` 생성자, `DefaultKeyPrefix`, `KeyPrefix`, UTF-8 로 바로 직렬화하는 선택 계약 `IUtf8SaveSerializer`.
- Network: 서버 응답을 도달성 모니터에 알리는 선택 계약 `IReachabilityFeedback` (`ReachabilityMonitor` 구현).
- Util: `WaitCache` 에 공유 `WaitForEndOfFrame`, `WaitForFixedUpdate`.

### Changed
- 라이브러리 전반의 반복 할당과 프레임당 비용을 줄였다(동작과 데이터 형식은 유지).
  - Collection: 모든 Uni 컬렉션이 구조체 열거자를 반환하고, 변경 통지와 직렬화에서 UniPair 를 재사용하며, 촘촘한 enum 의 `UniEnumMap` 은 배열로 조회한다.
  - EventBus: 타입별 채널의 스냅샷 배열로 발행해 lock 과 구독마다의 배열 생성을 없앴다. Scheduler 취소 정리를 한 번의 압축 패스로 바꿨다.
  - Save: `MarkDirty` 가 키마다 보류 객체를 재사용하고 자동 저장 스케줄을 다시 등록하지 않으며, `NewtonsoftSerializer` 가 JsonSerializer 를 재사용한다.
  - Security: `ProtectedString` 읽기 할당을 없애고, `AuthenticatedCipher` 가 AES·HMAC 객체를 재사용한다.
  - Network: 요청마다 보내던 도달성 확인을 마지막 상태가 오프라인일 때와 연결 오류·타임아웃 때로 미뤘다. JWT 만료 시각과 Bearer 헤더를 토큰별로 캐시한다.
  - Sprite·Spine 애니메이터, Sound, DOTween 등록, AssetLoader·UIStack 이벤트, Factory 생성 경로, EnumStringCache, Diagnostics 세션 로그, AppLovin 준비 확인의 비용을 줄였다.
- **호환성 주의**
  - `UniDictionary`, `UniObservableDictionary` 의 `Keys`/`Values` 반환 타입이 `ICollection` 에서 `Dictionary<,>.KeyCollection`/`ValueCollection` 으로 바뀌었다(LINQ 없이 `Keys.Contains` 를 쓰던 코드는 `ContainsKey` 로 바꿔야 함).
  - 촘촘한 enum 키의 `UniEnumMap` 은 열거와 직렬화 순서가 enum 값 순서가 된다.
  - Factory 의 새 인스턴스는 부모 아래에서 Awake/OnEnable 이 돌고, 풀 인스턴스는 자리를 잡은 뒤 활성화된다.
  - AdManager 기본 대기 시간 저장소가 광고 전용 접두어를 쓴다(이전 기록은 처음 읽을 때 옮김).

### Fixed
- `UniReactiveList`, `UniReactiveDictionary`: 요소가 null 속성명(전체 변경)으로 알리면 예외가 나던 문제.
- `UniObservableHashSet.SymmetricExceptWith` 가 입력을 두 번 열거하던 문제.
- Scheduler: 즉시 발화 콜백 안에서 스스로 취소하거나 정지한 스케줄이 같은 프레임에 한 번 더 발화하던 문제. `SubscriptionToken.Dispose` 동시 호출이 겹치던 문제.
- `PlayerPrefsSaveStorage`: 같은 접두어의 인스턴스끼리 키 목록을 덮어써 다른 인스턴스의 키가 목록에서 사라지던 문제.

## [0.10.0] - 2026-12-11

### Added
- `SpriteAnimation` 모듈 (코어). 스프라이트 시트 애니메이션을 Spine 처럼 트랙·큐·이벤트·종료 결과로 재생한다.
  - `SpriteSheetAsset`: 프레임 목록(이름·스프라이트·기준점)과 애니메이션 목록(FPS·왕복·칸별 길이·칸별 이벤트). 애니메이션은 프레임을 이름으로 찾아 시트를 다시 구워도 이어진다.
  - `SpriteAnimationState`: 렌더러와 분리된 재생 상태. 트랙별 `Play`/`Queue`/`PlayFor`/`QueueFor`, `ClearTrack`/`ClearAll`/`CancelAll`, `SetTime`/`SetNormalizedTime`, 기준점 조회. 한 번에 여러 칸을 지나쳐도 사이 칸 이벤트를 시간 순서대로 한 번씩 보내고, 반복이 `MaxCatchUpLoops` 바퀴를 넘으면 오래된 바퀴는 건너뛴다.
  - `SpriteAnimHandle`: `OnStart`/`OnEnd`/`OnComplete`/`OnInterrupt`/`OnLoop`/`OnEvent`(값 포함)/`OnAnyEvent`/`Cancel`/`WaitAsync`. `SpritePlayResult` 는 `SpinePlayResult` 와 같은 의미다. 콜백 등록과 호출에 할당이 없다.
  - `SpriteSheetAnimator`: SpriteRenderer 로 그리는 컴포넌트. 트랙 1 부터 정렬 순서를 올린 렌더러로 겹쳐 그리고, 화면 밖이면 그리기만 건너뛴다. 꺼질 때 모든 재생을 OwnerInactive 로 끝내 풀 재사용 시 이전 콜백이 오지 않는다.
  - `SpriteAnimationTicker`: 애니메이터마다 Update 를 두지 않고 숨은 티커 하나가 LateUpdate 에서 모두 진행한다.
  - `SpriteAnimationNameAttribute`: 애니메이션 이름 칸을 시트의 드롭다운으로 표시한다.
- `CocoaLib.SpriteAnimation.UI` (ugui 설치 시): `SpriteSheetGraphic`. UI Image 로 그리고, 프레임마다 크기와 피벗을 맞춰 잘라 낸 시트에서도 위치가 흔들리지 않는다.
- 스프라이트 애니메이션 에디터 도구.
  - 폴더 굽기(`Create > Cocoa > Lib > Sprite Sheet from Folder`): 투명 가장자리 잘라 내기, 픽셀 비교 중복 제거, MaxRects 배치, 최대 크기를 넘으면 여러 장으로 나눔. 다시 구워도 같은 이름의 스프라이트 참조와 기준점이 유지된다.
  - JSON 가져오기(`Create > Cocoa > Lib > Sprite Sheet from JSON`): Aseprite·TexturePacker 의 Hash·Array 형식. 태그, 프레임별 길이, 재생 방향, 슬라이스 기준점과 피벗을 옮기고 텍스처는 다시 패킹하지 않는다.
  - 편집 창(`Cocoa > Lib > Sprite Animation`): 프레임 격자, 애니메이션 추가·복제·삭제, 칸 순서와 길이, 이벤트와 기준점 편집, 피벗 고정 미리보기. Undo 를 지원한다.
  - 원본이나 설정이 바뀌면 다시 굽기·가져오기 필요 표시, 애니메이션·이벤트 이름 상수 생성.
- 공통 애니메이션 계약 (`Cocoa.Lib.Common`): `IAnimationPlayer`, `AnimationHandle`, `AnimationEndReason`. `SpineAnimator` 와 스프라이트 애니메이터가 구현해, 캐릭터를 Spine 에서 스프라이트 시트로 바꿔도 재생 코드를 고치지 않아도 된다.
- `SpineAnimator.HasAnimation`, `SpineHandle`·`SpriteAnimHandle` 에서 `AnimationHandle` 로 바꾸는 변환 연산자.

### Changed
- 레드닷 디버거 창 메뉴를 `Window > Cocoa > Reddot Debugger` 에서 `Cocoa > Lib > Reddot Debugger` 로 옮겼다.
- `SpineAnimator`: 콜백을 멀티캐스트 델리게이트 대신 재사용하는 리스트로 보관해, 두 번째 구독자부터 생기던 델리게이트 결합 할당과 이벤트 딕셔너리·`CancelAll` 목록 할당을 없앴다.

### Fixed
- `SpineAnimator`: 구독자 하나가 예외를 던지면 같은 콜백의 나머지 구독자가 호출되지 않던 문제. 앞 구독자가 재생을 끝내면 남은 이벤트 구독자는 부르지 않는다.
- `SpineAnimator`: 이벤트 콜백 안에서 `Cancel` 뒤 `Play` 하면 기록이 재사용되어 옛 이벤트가 새 재생의 콜백으로 전달될 수 있던 문제.

## [0.9.0] - 2026-12-08

### Added
- 선택 모듈 `CocoaLib.Ads` (UniTask 설치 시에만 컴파일). 여러 광고 SDK 를 우선순위대로 묶어 보여 주고, 결과를 콜백 대신 `AdResult` 로 돌려준다.
  - `AdManager`: 먼저 추가한 공급자부터 고르고 실패하면 다음 공급자로 넘긴다. 나중에 추가한 공급자는 `InitializeAsync` 를 다시 부를 때 초기화한다.
  - 배치 위치별 대기 시간(`SetCooldown`)을 저장소에 남겨 재실행 뒤에도 이어 가고, `TimeProvider` 로 서버 시각을 써서 기기 시계 조작으로 건너뛰지 못하게 한다. `RequireTrustedTime` 을 켜면 서버 시각이 없는 동안 막는다.
  - 광고 제거 상태(`IsAdFree`)에서 보상형은 광고 없이 보상을 주고 전면은 띄우지 않는다.
  - 광고가 화면에 뜬 뒤에는 취소해도 결과를 끝까지 기다려 이미 본 광고의 보상이 사라지지 않는다. 결과가 오지 않으면 포그라운드 시간만 세어 `ShowTimeout` 뒤 Timeout 으로 끝낸다.
  - 보여 주는 동안 게임 소리를 멈추고, `RevenuePaid`·`AdShowing`·`AdCompleted` 이벤트로 매출과 분석 로그를 넘긴다.
  - `AdResult`, `AdShowStatus`, `AdFormat`, `AdRevenue`, 계약 `IAdProvider`, 테스트용 `SimulatedAdProvider`.
- `CocoaLib.Ads.AppLovin`: `AppLovinMaxProvider` (AppLovin MAX 설치 시). 광고 단위별 로드 재시도, 닫힌 뒤 늦게 오는 보상 이벤트 대기(`RewardGraceSeconds`), 자신의 광고 단위 매출만 전달한다.
- `Reddot` 모듈 (코어). 레드닷 목록 에셋에 키와 부모를 적어 두면 정적 매니저가 개수를 부모로 전파한다.
  - `ReddotManager`: `On`/`Off`/`SetCount`/`Add`/`Subtract`/`Clear`/`ClearAll`, `GetCount`/`IsOn`, `Subscribe`, `Link`, `Changed`. 부모가 여럿인 구조에서 같은 조상에 중복으로 더하지 않고, 순환 관계는 거부한다.
  - `On("NewItem", 22)` 처럼 ID 를 붙인 레드닷을 지원하고, 꺼져 있고 보는 컴포넌트가 없는 ID 레드닷은 자동으로 해제한다.
  - 알림 도중 구독 해제·재바인딩·재생성이 일어나도 마지막 값이 맞도록 처리했다. 메인 스레드가 아닌 곳의 호출은 거부한다.
  - `ReddotRegistry`, `ReddotKeyAttribute`: 레드닷 목록과 키 선택 어트리뷰트.
- `CocoaLib.Reddot.Unity` (ugui 설치 시): `ReddotBadge` 로 레드닷을 표시하고 `ReddotAction` 으로 클릭·창 열기·창 닫기에 개수를 바꾼다. 나중에 생성되거나 꺼져 있던 UI 도 등록 즉시 현재 개수로 맞춘다.
- 레드닷 에디터 도구: 키 드롭다운(설명, 부모 사슬, 플레이 중 개수), 목록 검사와 관계 미리보기, 키 상수 생성, 디버거 창(`Window > Cocoa > Reddot Debugger`).

## [0.8.1] - 2026-12-08

### Added
- `Diagnostics` 모듈 (코어). 비정상 종료와 이상 상태를 세션 로그와 함께 보고서로 보낸다.
  - `CrashReporter`: 실행 중 표시로 직전 실행의 비정상 종료를 감지한다. 모바일은 백그라운드 전환 시 표시를 내려 OS 정리를 오탐하지 않고, 데스크톱 다중 실행은 잠금 파일과 프로세스 확인으로 구분한다. 세션 로그를 직접 기록하고 에러는 즉시 내보낸다.
  - `ReportIssue`, `TryReportIssue`: 게임 코드나 플레이어가 이상 상태를 직접 보고한다. 반복 호출은 간격 제한으로 막고, 플레이어가 동의한 보고는 `HasConsent` 와 상관없이 보낸다.
  - 메인 스레드 멈춤 감지: 감시 스레드가 `HangThresholdSeconds` 넘게 신호가 끊긴 것을 기록하고 회복하면 Hang 보고서를 만든다. 백그라운드와 `IsHangDetectionSuspended` 동안은 쉰다.
  - `CrashReport`, `ReportKind`, `ICrashLogSender`: 보고서와 전송 계약. 동의가 있을 때만 보내고, 실패한 보고서는 `MaxPendingReports` 개까지 남겨 `MaxSendAttempts` 번의 실행에 걸쳐 다시 보낸다.
- `CocoaLib.Diagnostics.Network`: `NetworkCrashLogSender` (UniTask 설치 시). 보고서 정보와 로그 끝부분(기본 256KB)을 JSON 으로 POST 하고, `Redactor` 로 개인정보를 지울 수 있다.

## [0.8.0] - 2026-12-07

### Added
- `AuthenticatedCipher` (Security): AES-256-CBC 암호화 뒤 HMAC-SHA256 으로 서명하는 인증 암호화. 서명을 먼저 상수 시간으로 확인하고, associatedData 로 다른 맥락의 데이터 바꿔치기를 거부한다.
- `EncryptedSaveStorage` (Save): 다른 저장소를 감싸 쓸 때 암호화하고 읽을 때 변조를 확인한다. 세이브 키 이름을 서명에 넣고, 실패하면 백업으로 한 번 더 시도한 뒤 `IntegrityFailed` 를 알린다. `fallbackKeyProvider` 로 소유자가 바뀐 세이브를, `allowPlaintextRead` 로 기존 평문 세이브를 이전한다.
- `ISaveKeyProvider`, `DerivedSaveKeyProvider`: 앱 비밀값과 소유자 ID 로 세이브 키를 만든다. 소유자가 준비되지 않으면 키를 주지 않는다.
- `SaveArchive`, `SaveArchivePolicy`, `SaveArchiveInfo`: 시간별 세이브 사본 보관과 복구. 48시간은 시간마다, 30일은 하루에 하나를 남기고, 복구 직전 상태를 `PreRestore` 로 남긴다. 백그라운드 쓰기와 원자적 파일 교체를 지원한다.

## [0.7.0] - 2026-12-04

### Added
- `Security` 모듈 (코어, 외부 의존 없음). 메모리 변조, 속도 조작, 시각 조작을 감지한다.
  - `ProtectedInt`, `ProtectedLong`, `ProtectedFloat`, `ProtectedDouble`, `ProtectedBool`, `ProtectedString`: 쓸 때마다 새 키로 XOR 마스크하고 직렬화되는 평문 미끼로 변조를 감지한다. `TryGetTampered` 로 신고 없이 확인할 수 있다.
  - `TamperDetector`, `TamperInfo`: 메모리 변조를 한 번만 알리고 구독자 예외를 격리한다.
  - `ProtectedValueDrawer`: Protected 값을 인스펙터에서 원래 값으로 표시하고 편집한다.
  - `ICheatDetector`, `CheatDetectorBase`, `CheatDetection`: 실행 중 감지기의 공통 계약과 주기 검사 기반 클래스.
  - `SpeedHackDetector`, `TimeScaleGuard`: 허용 배속을 넘는 timeScale 과 서버 시각 대비 빨라진 게임 시계를 감지한다. 개발자가 `TimeScaleGuard.Set` 으로 바꾼 배속은 감지하지 않는다.
  - `TimeCheatDetector`, `TimeCheckResult`: 실행 중 기기 시계를 크게 옮기면 감지하고, 처음부터 틀린 시계는 `WrongClock` 으로 알린다.
  - `ITrustedTimeProvider`, `ServerTimeAnchor`: 믿을 수 있는 시각 공급 계약과 서버 시각 기반 구현. 백그라운드 전환, 기기 절전, `MaxAge` 초과 시 기준점을 버린다.
- `SystemPower`: 기기 절전 진입과 복귀를 운영체제 신호로 받는다(Windows 8 이상, 그 밖의 플랫폼은 `IsSupported` false).

### Fixed
- README 모듈 표에서 Spine 행과 Push 어셈블리 행이 섞여 있던 문제. Push 어셈블리는 선택 모듈 표로 옮겼다.

## [0.6.0] - 2026-12-03

### Added
- 선택 모듈 `CocoaLib.Push` (UniTask 설치 시에만 컴파일). 푸시 SDK, 토큰 전송, 포그라운드 로컬 알림, 토픽 정책을 조립한다.
  - `PushManager`: `InitializeAsync` 는 성공 여부를 돌려주고 동시 호출은 결과를 공유한다. 구독자가 없을 때 도착한 알림 열기 메시지를 보관하는 `TryConsumeOpenedMessage`, 로그인 뒤 재전송용 `ResendTokenAsync`, `Shutdown`.
  - `PushMessage`, `PushPermissionStatus`(SDK 가 결과를 주지 않는 `Unknown` 포함), `TopicResult`, `ForegroundAction`.
  - 계약 `IPushProvider`, `IPushTokenSink`, `ILocalNotifier`, `ITopicPolicy`.
- `CocoaLib.Push.Firebase`: `FirebaseMessagingProvider` (Firebase Messaging 설치 시). 알림을 눌러 들어온 메시지를 `NotificationOpened` 로 구분하고, 다른 스레드의 SDK 이벤트는 메인 스레드로 넘긴다.
- `CocoaLib.Push.MobileNotifications`: `UnityLocalNotifier` (Unity Mobile Notifications 설치 시).
- `CocoaLib.Push.Network`: `NetworkClientTokenSink`. 인증 필요 여부를 선택할 수 있고, 진행 중이거나 이미 등록한 토큰은 다시 보내지 않는다.

### Fixed
- `NetworkClient`, `ReachabilityMonitor`: 이벤트 구독자 하나가 예외를 던지면 나머지 구독자가 호출되지 않던 문제. 구독자마다 따로 호출하고 예외를 기록한다.

## [0.5.0] - 2026-12-02

### Added
- 선택 모듈 `CocoaLib.Spine` (spine-unity 설치 시에만 컴파일, Spine 4.2 이하와 4.3 이상 지원). Spine 재생을 핸들로 추적해 콜백이 오지 않는 경우를 결과로 알려준다.
  - `SpineAnimator`, `SpineHandle`: `Play`/`Queue` 가 돌려주는 핸들에 `OnEnd`/`OnComplete`/`OnInterrupt`/`OnEvent`/`OnAnyEvent` 를 이어 걸고, 재생이 끝나면 자동으로 해제한다. 재생 시작 도중 이전 재생의 콜백이 다시 `Play` 를 불러도 새 재생의 추적이 끊기지 않는다. UniTask 가 있으면 비활성 감시와 `WaitAsync` 를 쓸 수 있다.
  - `SpinePlayResult`: 완료, 중단, 취소, 대상 비활성, 애니메이션 없음.
  - `SpineAdapter`, `ISpineAnimator`: SkeletonAnimation 과 SkeletonGraphic 을 같은 계약으로 다룬다.
  - `SpineDiagnostics`: 애니메이션과 이벤트 존재 여부, 이름 목록 조회.
- README 에 모듈별 문서와 패키지별 수동 정의 심볼 표.

## [0.4.0] - 2026-12-02

### Added
- 선택 모듈 `CocoaLib.Network` (UniTask 설치 시에만 컴파일). 도달성 확인, 인증, 전송, 결과 분류, 재시도를 하나로 묶은 HTTP 요청 파이프라인.
  - `NetworkClient`, `NetworkClientConfig`: 401 은 토큰을 한 번 갱신한 뒤 재전송, 5xx·연결 오류·타임아웃·오프라인은 `RetryPolicy` 에 따라 재시도, `ClassifyHttpError` 로 서버 에러 형식에 맞춘 분류.
  - `NetworkRequest`, `RetryPolicy`, `HttpVerb`: 이어 쓰는 요청 빌더와 지수 백오프 + jitter 재시도 정책.
  - `NetworkResult<T>`, `NetworkStatus`, `NetworkOutcome`, `NetworkError`, `NetworkResultExtensions`: 예외 대신 상태로 돌려주는 결과와 `OnSuccess`/`OnFailure`/`OnError` 체이닝.
  - `ITransport`, `UnityWebRequestTransport`: 한 번의 송수신만 맡는 전송 계층.
  - `IReachabilityMonitor`, `ReachabilityMonitor`: HEAD 요청 기반 온라인 확인. 동시 확인은 한 번으로 합친다.
  - `IAuthProvider`, `JwtAuthProvider`, `ITokenStore`, `PlayerPrefsTokenStore`, `JwtHelper`, `AuthRefreshResult`: JWT 만료 선제 갱신, 동시 갱신 합치기, 갱신 제한 시간, 로그인·로그아웃 시 진행 중인 갱신 무효화.

### Fixed
- `AssetLoader`: 같은 키나 라벨을 로드 중에 다른 곳에서 또 요청하면 `InvalidOperationException` 이 나던 문제. 공유 로드 대기를 `Preserve` 대신 `UniTaskCompletionSource` 로 바꿨다.

## [0.3.0] - 2026-12-01

### Breaking
- `ResourceManager` 를 `AssetGroupManager` 로 이름 변경 (`UnityEngine.ResourceManagement.ResourceManager` 와의 모호한 참조 회피). 호출부의 클래스 이름만 바꾸면 된다.
- UniTask(`com.cysharp.unitask` 2.3.0 이상)가 설치되면 `COCOALIB_UNITASK` 가 자동으로 정의되어 `Factory.Preload`, `AsyncSingleton.InitializeAsync` 의 반환 타입이 `UniTask` 가 된다. `Task` 로 override 한 코드는 반환 타입을 바꿔야 한다. 기존 `UNITASK_SUPPORTED` 심볼은 더 이상 쓰지 않는다.
- `Factory.ResetToDefault` 이후 나가 있던 인스턴스는 Return 할 때 새 풀로 돌아가지 않고 파괴된다.

### Added
- `Factory.RemoveData(id)`, `Factory.RemoveData(T data)`: ID 단위 등록 제거. 풀에 남은 인스턴스는 파괴하고, 나가 있던 인스턴스는 Return 할 때 파괴한다.

### Changed
- `FactoryLoader`: 해제(`ReleaseKey`, `ReleaseLabel`, `ReleaseAll`)할 때 자신이 등록한 데이터를 Factory 에서 먼저 지운 뒤 에셋을 해제한다.
- `FactoryLoader.LoadAndPreloadAsync`: Preload 도중 해제되면 false 를 돌려준다.

### Fixed
- `UNITASK_SUPPORTED` 를 정의하면 코어 어셈블리에 UniTask 참조가 없어 컴파일 에러가 나던 문제.
- `Factory.ResetToDefault` 가 풀과 파괴 대기 큐의 인스턴스를 파괴하지 않고 버려 씬에 남던 문제.
- 에디터 모드에서 Factory 가 인스턴스를 파괴할 때 `Destroy` 에러가 나던 문제 (`DestroyImmediate` 사용).

## [0.2.0] - 2026-12-01
- Addressables 선택 모듈 `CocoaLib.Addressables` 추가 (UniTask, Addressables 설치 시에만 컴파일).
- `AssetLoader`: 참조 카운트로 핸들을 공유하는 에셋 로더, `AssetCacheKey` 캐시 키와 상태 스냅샷.
- `ResourceHandler`: 콜백으로 결과를 받는 로드 API.
- `ResourceManager`: 그룹 단위로 해제하는 리소스 관리자 (Prefab, Sprite, 기타 에셋).
- `FactoryLoader`, `AddressableSoundLoader`: Factory 프리팹, 사운드 등록 브리지.

## [0.1.1] - 2026-11-29
- SoundLibraryWindow: `Event` 가 `Cocoa.Lib.Event` 네임스페이스로 해석되던 컴파일 에러 수정 (`UnityEngine.Event` 명시).

## [0.1.0] - 2026-11-29
- UPM 패키지(git URL 설치) 구성 추가.
