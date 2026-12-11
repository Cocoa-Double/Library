# Changelog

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
