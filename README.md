# CocoaLib

라이브 서비스 모바일 게임에서 반복해서 만들게 되는 기반 코드(컬렉션, 이벤트, 세이브, 사운드, UI 스택, 마스터 테이블, 에셋 로딩, 네트워크, 푸시, Spine, 스프라이트 시트 애니메이션, 광고, 레드닷, 현지화)를 모은 Unity 라이브러리입니다. Unity 6000.0 이상을 대상으로 합니다.

## 설계 원칙

- **코어는 외부 의존이 없습니다.** UniTask, Addressables, Newtonsoft, DOTween, PrimeTween 을 쓰는 코드는 각각 게이트 어셈블리로 분리했고, 해당 패키지가 설치돼 있을 때만 컴파일됩니다(asmdef versionDefines).
- **실패는 예외가 아니라 결과로 돌려줍니다.** 세이브(`SaveResult`, `LoadResult<T>`)와 네트워크(`NetworkResult<T>`)는 상태 값으로 성공과 실패 사유를 구분합니다. 세이브 한 번, 요청 한 번의 실패가 게임 흐름 전체를 끊지 않게 하기 위해서입니다.
- **동시 요청을 한 번의 작업으로 합칩니다.** 같은 에셋 로드, 같은 도달성 확인, 동시에 받은 401 의 토큰 갱신은 진행 중인 작업 하나를 함께 기다립니다. 한 호출자가 취소해도 공유 작업은 계속됩니다.
- **스레드 전제를 문서에 적습니다.** Unity API 를 만지는 클래스는 메인 스레드 전용이며, 각 클래스의 XML 문서에 명시돼 있습니다.
- **Unity 와 .NET 타입 이름을 가리지 않습니다.** `HttpVerb`(System.Net.Http.HttpMethod), `AssetGroupManager`(ResourceManagement.ResourceManager), `Cocoa.Lib.Assets`(Addressables 정적 클래스)처럼 흔히 함께 쓰는 타입과 이름이 겹치지 않게 정했습니다.

## 설치 (Package Manager → git URL)

`Window > Package Manager > + > Install package from git URL...` 에 입력:

```
https://github.com/Cocoa-Double/Library.git
```

특정 버전 고정 (태그):

```
https://github.com/Cocoa-Double/Library.git#v0.12.1
```

또는 `Packages/manifest.json` 에 직접 추가:

```json
"com.cocoa.lib": "https://github.com/Cocoa-Double/Library.git#v0.12.1"
```

테스트(EditMode)는 `Tests/Editor` 에 있습니다. 패키지로 설치한 프로젝트에서 Test Runner 에 보이게 하려면 `Packages/manifest.json` 에 `"testables": ["com.cocoa.lib"]` 를 더하세요. 핫픽스 주입기 테스트(`CocoaLib.Hotfix.Editor.Tests`)는 Mono.Cecil 이 설치돼 있을 때만 컴파일됩니다.

## 모듈 한눈에 보기

| 모듈 | 네임스페이스 | 어셈블리 | 주요 타입 |
|---|---|---|---|
| Collection | `Cocoa.Lib.Collection` | `CocoaLib` | `UniDictionary`, `UniHashSet`, `UniEnumMap`, `UniArray2D`, `UniObservableList`, `UniReactiveList` |
| Event | `Cocoa.Lib.Event` | `CocoaLib` | `EventBus` |
| Util | `Cocoa.Lib.Util` | `CocoaLib` | `Log`, `Scheduler`, `CoroutineHandler`, `Factory<T>`, `Singleton<T>`, `AsyncSingleton<T>`, `AppLifecycle`, `SystemPower`, `EnumStringCache`, `WaitCache` |
| UI | `Cocoa.Lib.UI` | `CocoaLib`, `CocoaLib.UI.Unity` | `UIStack`, `BaseUI`, `UIBackHelper` |
| Tweening | `Cocoa.Lib.Tweening` | `CocoaLib` + 백엔드별 | `TweenHandle`, `DOTweenHandler`, `PrimeTweenHandler` |
| MasterTable | `Cocoa.Lib.MasterTable` | `CocoaLib`, `CocoaLib.Editor` | `MasterTableSO<TKey, T>`, Table Generator 창 |
| Save | `Cocoa.Lib.Save` | `CocoaLib` (+ Newtonsoft) | `SaveManager`, `FileSaveStorage`, `PlayerPrefsSaveStorage`, `EncryptedSaveStorage`, `SaveArchive`, `NewtonsoftSerializer` |
| Sound | `Cocoa.Lib.Sound` | `CocoaLib`, `CocoaLib.Editor` | `SoundManager`, `SoundDefinition`, `SoundLibrary`, Sound Library 창 |
| Security | `Cocoa.Lib.Security` | `CocoaLib`, `CocoaLib.Editor` | `ProtectedInt` 외 값 타입, `TamperDetector`, `SpeedHackDetector`, `TimeCheatDetector`, `TimeScaleGuard`, `ServerTimeAnchor`, `AuthenticatedCipher` |
| Addressables | `Cocoa.Lib.Assets` | `CocoaLib.Addressables` | `AssetLoader`, `AssetGroupManager`, `ResourceHandler`, `FactoryLoader<T>`, `AddressableSoundLoader` |
| Network | `Cocoa.Lib.Network` | `CocoaLib.Network` | `NetworkClient`, `NetworkRequest`, `RetryPolicy`, `JwtAuthProvider`, `ReachabilityMonitor` |
| Push | `Cocoa.Lib.Push` | `CocoaLib.Push` + SDK 별 | `PushManager`, `FirebaseMessagingProvider`, `UnityLocalNotifier`, `NetworkClientTokenSink` |
| Animation (공통) | `Cocoa.Lib.Common` | `CocoaLib` | `IAnimationPlayer`, `AnimationHandle`, `AnimationEndReason` |
| SpriteAnimation | `Cocoa.Lib.SpriteAnimation` | `CocoaLib`, `CocoaLib.SpriteAnimation.UI`, `CocoaLib.Editor` | `SpriteSheetAsset`, `SpriteSheetAnimator`, `SpriteSheetGraphic`, `SpriteAnimHandle`, `SpriteSheetVariantAsset`, Sprite Animation 창 |
| Spine | `Cocoa.Lib.Spine` | `CocoaLib.Spine` | `SpineAnimator`, `SpineHandle`, `SpineAdapter`, `SpineDiagnostics` |
| Diagnostics | `Cocoa.Lib.Diagnostics` | `CocoaLib` (+ `CocoaLib.Diagnostics.Network`) | `CrashReporter`, `CrashReport`, `NetworkCrashLogSender` |
| Reddot | `Cocoa.Lib.Reddot` | `CocoaLib`, `CocoaLib.Reddot.Unity`, `CocoaLib.Editor` | `ReddotManager`, `ReddotRegistry`, `ReddotBadge`, `ReddotAction`, Reddot Debugger 창 |
| Ads | `Cocoa.Lib.Ads` | `CocoaLib.Ads` + SDK 별 | `AdManager`, `AdResult`, `AppLovinMaxProvider`, `SimulatedAdProvider` |
| Localization | `Cocoa.Lib.Localization` | `CocoaLib.Localization`, `CocoaLib.Localization.UI`, `CocoaLib.Localization.Editor` | `Localizer`, `AutoLocalizedText`, `AutoLocalizedDropdown`, `LanguageDropdown`, `LocalizedFonts`, `AutoLocalizedFont` |
| Desktop | `Cocoa.Lib.Desktop` | `CocoaLib.Desktop`, `CocoaLib.Desktop.UI`, `CocoaLib.Editor` | `DesktopWindow`, `DesktopDragHandle`, `DesktopTray`, `DesktopStartup`, `DesktopSpace`, `PixelAlphaHitTester`, 프로젝트 설정 점검 |
| Patch | `Cocoa.Lib.Patch` | `CocoaLib.Patch` (+ `CocoaLib.Patch.Addressables`), `CocoaLib.Hotfix.Editor` | `PatchClient`, `PatchKillSwitch`, `RemoteConfig`, `RemoteConfigPatchHandler`, `MasterTablePatchHandler`, `AddressablesCatalogPatchHandler`, `PatchTrustStore`, `PatchSigner` |
| Hotfix | `Cocoa.Lib.Hotfix` | `CocoaLib.Hotfix`, `CocoaLib.Hotfix.Editor` (+ `CocoaLib.Hotfix.Editor.Cecil`, `CocoaLib.Hotfix.HybridCLR`, `CocoaLib.Hotfix.Editor.HybridCLR`) | `[Hotfixable]`, `[NoHotfix]`, `[HotfixPatch]`, `HotfixRuntime`, `HotfixPatchHandler`, `HybridClrHotfixAssemblyLoader`, IL 주입기, 패치 빌더, 서명 CLI |

## 모듈 소개

### Collection

Unity 인스펙터에 보이고 JsonUtility 로 왕복 직렬화되는 컬렉션입니다.

- `UniDictionary`, `UniHashSet`: 직렬화 백킹 리스트를 두어 인스펙터 편집 값이 런타임 컬렉션에 양방향으로 반영됩니다.
- `UniObservable*`: 추가, 제거, 교체 시점에 변경을 통지합니다. 인스펙터 미러는 지연 동기화해 런타임 비용을 줄였습니다.
- `UniReactiveList`, `UniReactiveDictionary`: 요소 내부의 `INotifyPropertyChanged` 까지 구독해 통지합니다.
- `UniEnumMap`: enum 키 전용 맵입니다. 누락 키 처리 정책을 고를 수 있고, 값이 0부터 촘촘한 enum 은 사전 대신 배열로 조회합니다.
- 모든 컬렉션의 `foreach` 는 구조체 열거자를 써서 박싱과 할당이 없습니다.

### Event

메시지 타입 자체를 채널 키로 쓰는 이벤트 버스입니다. 발행과 구독의 시그니처가 컴파일 타임에 검증됩니다.

```csharp
public readonly struct GoldChanged
{
    public readonly long Amount;
    public GoldChanged(long amount) { Amount = amount; }
}

//== 구독을 GameObject 수명에 묶어 파괴될 때 자동으로 해제합니다.
EventBus.Default.SubscribeFor<GoldChanged>(this, e => _label.text = e.Amount.ToString());
EventBus.Default.Publish(new GoldChanged(1200));
```

발행은 타입별 채널의 스냅샷 배열만 읽어 lock 과 할당이 없고, 스냅샷은 구독이 바뀐 뒤 첫 발행에서 한 번만 다시 만듭니다.

### Util

- `Scheduler`: Update 위에서 도는 간격, 기간, 1회 콜백 스케줄러. 등록 결과는 다른 시스템의 ID 와 섞이지 않는 `ScheduleHandle` 입니다. `RegisterIntervalWithState` 처럼 `WithState` 가 붙은 버전은 상태를 박싱 없이 넘겨 클로저 할당을 없앱니다.
- `CoroutineHandler`: MonoBehaviour 가 아닌 객체에서 코루틴을 실행하고 일시정지, 재개합니다.
- `Factory<T>`: ID 별 프리팹 풀. 미리 만들기(`Preload`), 개수 맞추기(`EnsureCount`), 자동 파괴 한도, 개별 등록 제거(`RemoveData`)를 지원합니다. `CreateWith(id, param)` 은 `IInitialize<TParam>` 을 구현한 인스턴스에 초기화 값을 박싱 없이 넘깁니다.
- `AppLifecycle`: 종료와 백그라운드 전환을 MonoBehaviour 없이 구독합니다.
- `SystemPower`: 노트북 덮개 닫기 같은 기기 절전 진입과 복귀를 운영체제 신호로 받습니다(Windows 8 이상).
- `EnumStringCache`, `WaitCache`: enum 문자열 변환과 `WaitForSeconds` 생성의 GC 할당을 없앱니다.
- 인스펙터 어트리뷰트 `ShowIf`, `ReadOnly`, `ArrayTitle`.

### UI

레이어별로 열린 UI 를 추적하고 Back(ESC, 안드로이드 뒤로 가기)을 중재하는 순수 C# 스택입니다. 특정 UI 프레임워크에 묶이지 않습니다.

- `UIStack`: 우선순위가 높은 레이어의 최상단부터 닫고, 전역 차단과 UI 별 차단(`IUIBlockable`)을 지원합니다.
- `BaseUI`: 표시와 숨김에 맞춰 스택에 자동으로 등록, 해제되는 MonoBehaviour 베이스입니다. uGUI 와 UI Toolkit 모두에 씁니다.

### Tweening

DOTween 과 PrimeTween 을 같은 핸들(`TweenHandle`)과 전역 제어(`ITweenController`)로 다룹니다. 받는 쪽은 어떤 백엔드를 쓰는지 몰라도 됩니다.

### MasterTable

구글 시트를 C# 테이블 클래스와 데이터 에셋으로 만드는 파이프라인입니다. 메뉴 `Cocoa/Lib/Table Generator` 에서 엽니다.

- 헤더 접두사(`n_`=int, `s_`=string, `e_`=enum, `ns_`=List<int> …)로 필드 타입을 정하고, 같은 접두사 컬럼(RewardID / RewardCount)은 서브 클래스 하나로 묶습니다.
- 생성한 클래스는 컴파일된 뒤에야 데이터를 넣을 수 있어 코드 생성과 데이터 주입을 2패스로 나눴습니다.
- 한 시트의 모든 행은 에셋 하나(`MasterTableSO<TKey, T>`)에 담기고, 키 조회는 처음 한 번 만든 Dictionary 로 O(1) 입니다.
- 변환에 실패한 셀은 컬럼별로 묶어 한 줄씩 보고해, 오타가 조용히 0 이 되지 않게 합니다.
- 큰 테이블은 로딩 화면에서 `Warmup()` 으로 키 조회 사전을 미리 만들어 첫 조회의 끊김을 옮길 수 있고, `foreach` 는 박싱 없이 순회합니다.
- 설정의 Localization Sheets 에 시트를 등록하면 생성 코드에 `[LocalizationTable]` 이 붙고, Localization 모듈이 그 테이블을 String Table Collection 으로 동기화합니다(아래 Localization 참고).

### Save

직렬화기(`ISaveSerializer`)와 저장 매체(`ISaveStorage`)를 조합하는 세이브 계층입니다.

```csharp
SaveManager.Default.Save("inventory", inventory);

LoadResult<Inventory> loaded = SaveManager.Default.Load<Inventory>("inventory");
if (loaded.Status == SaveStatus.NotFound)
{
    //== 최초 실행. Corrupted 와 구분해야 손상된 세이브를 새 데이터로 덮어쓰지 않습니다.
}
```

- `FileSaveStorage`: 임시 파일에 끝까지 쓰고 디스크로 내린 뒤 이름을 바꾸는 원자적 쓰기. 직전 기록본을 백업으로 남겨, 읽은 데이터를 해석하지 못하면 백업을 한 번 더 시도합니다.
- 버전 봉투와 마이그레이터 체인(v1 → v2 → v3), 자동 저장, 백그라운드 저장.
- `NewtonsoftSerializer`, `PooledJsonSerializer`: Unity 직렬화 규칙을 따르는 ContractResolver 를 써서 JsonUtility 로 저장하던 데이터와 호환됩니다.
- `MarkDirty(key, data)`: 매 프레임 불러도 할당 없이 표시만 하고, 자동 저장 시점에 한 번 기록합니다.
- `PlayerPrefsSaveStorage(keyPrefix)`: 접두어마다 키 목록을 하나로 공유해, 같은 접두어의 인스턴스가 여럿이어도 서로의 키를 지우지 않습니다.

**암호화와 시간별 백업**

```csharp
var fileStorage = new FileSaveStorage();
var keys = new DerivedSaveKeyProvider(AppSecret, () => accountId);
var encrypted = new EncryptedSaveStorage(fileStorage, keys);
encrypted.IntegrityFailed += key => Report(key);
SaveManager.Default.Configure(storage: encrypted);

var archive = new SaveArchive(fileStorage, "archive_" + accountId);  // 암호화된 원문 그대로 보관
archive.Take();
```

- `EncryptedSaveStorage`: 다른 저장소를 감싸 AES-256 으로 암호화하고 HMAC-SHA256 서명을 붙입니다(`AuthenticatedCipher`). 파일을 고치거나 다른 키, 다른 계정의 파일을 옮겨 오면 열리지 않고 `IntegrityFailed` 가 발생합니다. 계정 연동처럼 소유자가 바뀌면 `fallbackKeyProvider` 로 이전 키를 넘기고, 평문 세이브를 이전할 때는 `allowPlaintextRead` 를 잠시 켭니다.
- `DerivedSaveKeyProvider`: 앱 비밀값과 소유자 ID 로 키를 만듭니다. 소유자가 준비되지 않았으면 키를 주지 않아 틀린 키로 저장하지 않습니다.
- `SaveArchive`: 최근 48시간은 시간마다, 30일까지는 하루에 하나씩 세이브 사본을 남기고 원하는 시점으로 복구합니다(`TryRestore`, 복구 되돌리기 `PreRestore`). 기기 시계가 틀려도 최신 사본은 지우지 않습니다.
- 클라이언트에 있는 키는 결국 꺼낼 수 있습니다. 파일 조작과 계정 간 세이브 이동을 막는 장치이므로 중요한 값은 서버에서 다시 검증하세요.

### Sound

채널별 볼륨과 음소거, AudioSource 풀링, 페이드를 다루는 재생 관리자입니다.

- `SoundDefinition` 에셋에 ID, 채널, 클립, 기본 볼륨을 담고 `SoundLibrary` 로 묶어 한 번에 등록합니다.
- 에디터 도구: 채널별 Sound Library 창(검색, 순차 미리듣기, ID 중복 검사), 파일 이름 접두사(`bgm_`, `sfx_`)로 정의를 자동 생성하는 임포트 후처리.

### Security

메모리 검색기로 값을 고치는 치트, 게임 속도를 올리는 치트, 기기 시계를 옮기는 치트를 감지합니다. 감지 후 대응(서버 신고, 경고, 차단)은 게임이 정합니다.

```csharp
[SerializeField] private ProtectedInt _gold = 100;   // int 처럼 그대로 씁니다

TamperDetector.Detected += info => Report(info.ToString());

var anchor = new ServerTimeAnchor();
var speed = new SpeedHackDetector();
var time = new TimeCheatDetector(anchor);
speed.Detected += d => Report(d.ToString());
time.Detected += d => Report(d.ToString());
speed.Start();
time.Start();

// 서버 응답마다
anchor.SetServerTime(res.ServerUnixTime);
speed.SubmitTrustedTime(res.ServerUnixTime);
time.CheckNow();

// 배속 기능
TimeScaleGuard.Set(2f);
```

- `ProtectedInt`, `ProtectedLong`, `ProtectedFloat`, `ProtectedDouble`, `ProtectedBool`, `ProtectedString`: 실제 값은 쓸 때마다 새 키로 XOR 마스크하고, 평문 미끼를 함께 둡니다. 검색기로 찾은 미끼를 고치면 읽는 순간 `TamperDetector` 가 알립니다. 인스펙터에서는 원래 값으로 보이고 편집됩니다.
- `SpeedHackDetector`: `Time.timeScale` 이 `TimeScaleGuard` 로 정한 허용 배속을 넘는지, 서버 시각이 흐른 만큼 게임 시계가 더 빨리 흐르는지 봅니다.
- `TimeCheatDetector`: 기기 시계와 믿을 수 있는 시각(`ITrustedTimeProvider`)의 차이가 실행 중에 크게 바뀌면 감지합니다. 처음부터 틀린 시계는 `WrongClock` 결과로만 알리고, 틀린 시계를 바로잡은 것은 감지하지 않습니다.
- `ServerTimeAnchor`: 서버 시각에 단조 시계로 흐른 시간을 더해 현재 시각을 추정합니다. 백그라운드 전환, 기기 절전, 오래된 기준점(`MaxAge`)에서는 판단을 보류해 오탐을 막습니다.
- 감지기는 `ICheatDetector` 계약을 따르고, 한 번 감지하면 `Reset` 전까지 다시 알리지 않습니다.
- 메모리를 직접 고치는 도구를 막는 장치이지, 디버거나 코드 변조까지 막지는 않습니다. 중요한 값은 서버에서 다시 검증하세요.

### Diagnostics

비정상 종료, 게임이 알아챈 이상 상태, 메인 스레드 멈춤을 세션 로그와 함께 보고서로 보냅니다. 첫 씬의 루트 오브젝트에 `CrashReporter` 를 붙입니다.

```csharp
CrashReporter.Instance.Sender = new NetworkCrashLogSender(client, "/diagnostics/crash");
CrashReporter.Instance.CrashDetected += report => ShowConsentPopup();   // 동의 후 HasConsent = true

// 게임이 이상 상태를 알아챘을 때
CrashReporter.TryReportIssue($"캐릭터 10초 정지 (state={state})");

// 문의 화면의 "로그 보내기" 버튼
CrashReporter.TryReportIssue("플레이어 문의", userConsented: true);
```

- 비정상 종료: 실행 중 표시(running flag)를 시작하면 1, 정상 종료하면 0, 모바일에서 앱을 내리면 0 으로 바꿉니다. 다음 실행에서 1 이 남아 있으면 비정상 종료입니다. 백그라운드에서 OS 가 앱을 정리하는 것은 크래시로 보지 않고, 데스크톱 다중 실행은 잠금 파일로 구분합니다.
- 세션 로그: 모바일에는 Unity 로그 파일이 없어 직접 기록합니다. 에러는 즉시 디스크로 내려 크래시 직전 로그가 남습니다.
- 직접 보고(`ReportIssue`): 지금까지의 세션 로그 사본으로 보고서를 만듭니다. 게임 루프의 반복 호출은 간격 제한으로 막습니다.
- 멈춤 감지(`HangThresholdSeconds`, 기본 꺼짐): 감시 스레드가 메인 스레드 신호를 지켜보고, 회복하면 Hang 보고서를 만듭니다. 동기 씬 로드처럼 일부러 멈추는 동안은 `IsHangDetectionSuspended` 로 제외합니다.
- 전송은 동의(`HasConsent`, 인스펙터 또는 코드)가 있을 때만 하고, 실패한 보고서는 남겨 다음 실행에서 다시 보냅니다. `NetworkCrashLogSender` 는 로그 끝 256KB 만 보내고 `Redactor` 로 개인정보를 지울 수 있습니다.
- WebGL 은 종료 신호가 없어 동작하지 않고, 에디터에서는 기본으로 꺼져 있습니다.

### Reddot

레드닷 목록 에셋에 키와 부모를 적어 두면, 레드닷을 켜고 끌 때 부모 레드닷의 개수가 함께 바뀝니다. 상태는 매니저가 들고 있어 UI 가 아직 없거나 꺼져 있어도 개수가 정확히 쌓입니다.

`Create > Cocoa > Lib > Reddot Registry` 로 목록을 만들어 `Resources/ReddotRegistry` 에 두면 자동으로 읽습니다. 맨 위 레드닷(Hamburger)도 부모 없이 항목으로 추가합니다.

| key | parents |
|---|---|
| Hamburger | |
| Inventory | Hamburger |
| NewItem | Inventory |
| Mail | Hamburger |

```csharp
ReddotManager.On("NewItem", 22);    // NewItem#22 → NewItem, Inventory, Hamburger 가 1 씩 오름
ReddotManager.SetCount("Mail", 3);  // 서버에서 받은 우편 3통 → Mail 3, Hamburger 4
ReddotManager.Subtract("Mail");     // 우편 하나 읽음 → Mail 2, Hamburger 3
ReddotManager.Clear("Inventory");   // 인벤토리를 닫음 → 아래 레드닷이 모두 꺼지고 Hamburger 에서 그만큼 빠짐
```

- `ReddotBadge`: 레드닷을 보여 주는 컴포넌트. Awake 에서 등록하므로 나중에 생성되거나 비동기로 만들어진 UI 도 현재 개수로 맞춥니다. 점 오브젝트를 꺼 둔 채 저장하려면 항상 켜진 부모에 붙이고 Target 을 지정하세요. 아이템 칸은 Use Id 를 켜고 `SetId(itemId)` 를 부릅니다.
- 서버 동기화처럼 많은 레드닷을 한꺼번에 바꿀 때는 `using (ReddotManager.BeginBatch()) { ... }` 로 묶으면, 끝날 때 합계가 바뀐 레드닷마다 한 번만 알립니다. 정수 ID 는 `On("NewItem", 22)` 처럼 int/long 오버로드로 박싱 없이 붙습니다.
- `ReddotAction`: 클릭, 창 열기, 창 닫기에 개수를 바꾸는 컴포넌트. 창 닫기는 기본으로 그 오브젝트 자신이 꺼질 때만 실행해 씬 전환이나 앱 종료로 레드닷이 지워지지 않습니다.
- `On` 은 꺼져 있을 때만 1 로 켜고, `Subtract`/`Off` 는 자기 개수만 바꿉니다. 아래 레드닷 때문에 켜진 부모를 끄려면 `Clear` 를 씁니다.
- 부모가 여럿이어도 같은 조상에는 한 번만 세고, 순환 관계는 거부합니다. 알림 도중 구독이 풀리거나 다시 바인딩돼도 마지막 표시 값이 맞습니다.
- 에디터: 키 칸 드롭다운(설명, 부모 사슬, 플레이 중 개수), 목록 검사와 관계 미리보기, 키 상수 생성, `Cocoa > Lib > Reddot Debugger`.

### SpriteAnimation

스프라이트 시트 애니메이션을 Spine 처럼 트랙, 큐, 이벤트, 종료 결과로 재생합니다. 이미지 폴더, PNG 여러 장, GIF, Aseprite·TexturePacker JSON, 격자 시트 PNG 를 전용 창에 끌어다 놓아 시트를 만들고, 같은 창에서 애니메이션과 이벤트를 편집하고 씬에 배치합니다.

```csharp
[SerializeField] private SpriteSheetAnimator _animator;

_animator.Play("attack")
    .OnEvent("hit", OnHit)                        //== 칸 이벤트. Action<SpriteEvent> 로 값(int/float/string)도 받습니다.
    .OnComplete(ReturnToIdle);

_animator.Play("slash_fx", track: 1);              //== 트랙 1 은 몸통 위에 겹쳐 그리고, 끝나면 사라집니다.
if (_animator.TryGetSocketPosition("muzzle", out Vector3 muzzle))   //== 프레임마다 편집한 기준점의 월드 위치
{
    SpawnBullet(muzzle);
}
```

**Sprite Animation 창을 열고 파일을 끌어다 놓기**

1. `Cocoa > Lib > Sprite Animation` 창을 엽니다.
2. 이미지 폴더, PNG 여러 장, GIF(여러 개 가능), Aseprite/TexturePacker JSON(텍스처와 함께), 격자 시트 PNG 를 창에 끌어다 놓습니다. Project 창 파일도, 탐색기·Finder 의 파일도 됩니다(프로젝트 밖 파일은 고른 Assets 폴더로 복사, 기본 `Assets/Art/SpriteSheets/이름/`).
3. 만들기 패널에서 이름, 저장 폴더, 도트(픽셀 아트), 피벗, PPU 와 파일마다의 애니메이션 이름·반복·격자 칸을 확인하고 `만들기` 를 누릅니다. 시트를 굽고 첫 애니메이션을 바로 재생합니다. 문제가 있으면 패널 안에 이유가 보입니다.
4. 프레임 격자를 누른 뒤 ← → (↑ ↓ 는 한 줄, Home·End) 로 넘겨 보면 아래 미리보기가 그 프레임을 크게 보여 줍니다. Shift 로 범위를 고르고 Space 로 그 범위를 반복 재생해 보며 나눌 곳을 정한 뒤 `새 애니메이션` 을 누릅니다. 칸 목록도 ↑ ↓ 로 칸을 옮기며 볼 수 있습니다.
5. 같은 창에서 프레임을 골라 애니메이션을 만들고 칸 길이, 이벤트, 기준점(모든 칸에 복사 가능)을 편집합니다. 굽기 설정과 원본은 가운데 위 `시트 설정` 에서 고치고 `다시 굽기` 를 누릅니다(바뀌면 ● 표시).
6. GIF·이미지를 더 넣으려면 시트가 열린 창에 끌어다 놓고 `이 시트에 추가` 를 고르거나, `시트 설정` 의 `GIF·이미지 추가` 를 누릅니다. 파일마다 애니메이션 하나가 같은 시트에 들어가 타임라인에서 겹칠 수 있습니다.
7. `씬에 배치` 로 Scene 뷰 가운데에 `SpriteSheetAnimator` 오브젝트를 만듭니다(Play 모드에서 재생). 다른 오브젝트 아래에 두려면 시트·애니메이션 줄을 Hierarchy 로 끌어다 놓고, UI 는 Canvas 아래 오브젝트를 고른 채 `UI 에 배치` 로 `SpriteSheetGraphic` 을 만듭니다.
8. (선택) `이 시트로 타임라인 만들기` 로 고른 애니메이션을 바닥에 깐 타임라인(`애니메이션_mix`)을 만들고, `Cocoa > Lib > Sprite Timeline` 창 왼쪽 아래 재료 목록에서 애니메이션·프레임을 레이어로 끌어다 놓아(예: 숨쉬기 위에 눈 깜빡임) 굽습니다. 구운 뒤 그 창의 `씬에 배치` 로 바로 배치할 수 있습니다. 한 번만 재생할 애니메이션은 왼쪽 패널의 반복을 끄고 구우세요. 빈 트랙을 누르고 끌면 블록을 여러 개 고르고(Shift·Ctrl/Cmd 클릭으로 더하기, Shift 를 누르면 블록 위에서 시작해도 사각형으로 고르기, Ctrl/Cmd+A 전체, Esc 비우기), 고른 블록은 함께 끌어 옮기거나 복제·삭제·왼쪽 정렬·붙여 놓기 하며 오른쪽 패널에서 위치·기준점·반복을 한꺼번에 바꿉니다. 시트 원본(GIF·이미지·JSON 등)을 고쳤으면 타임라인 창 툴바의 `시트 다시 굽기`(JSON 은 `시트 다시 가져오기`, 나눈 텍스처는 `시트 다시 읽기`, 원본이 바뀌면 ● 표시)로 창을 옮기지 않고 시트를 다시 만들며, 한 번 이상 구운 타임라인은 이어서 다시 구워집니다.

- 놓은 파일로 종류를 알아냅니다: 폴더 하나는 폴더, 이미지 여러 장은 파일 목록(한 장이 한 프레임), GIF 가 있으면 GIF·격자 목록(파일마다 애니메이션 하나, 지연으로 FPS·칸 길이, 반복 표시로 반복), 이미지 한 장은 격자 칸마다(왼쪽 위부터, 빈 칸 건너뛰기), JSON 은 가져오기. 이미지만 놓았으면 종류를 패널에서 바꿀 수 있습니다. 그림의 긴 변이 256 픽셀 이하면 도트가 켜진 채 시작합니다.
- GIF 는 외부 도구 없이 읽습니다(GIF87a/89a, 인터레이스, 투명색, 처리 방법 0~3, 화면보다 작은 프레임 합성, 20 ms 보다 짧은 지연은 브라우저처럼 100 ms). 원본이 바뀌면 다시 굽기 필요로 표시되고, 다시 구워도 같은 위치 칸의 이벤트가 남습니다. 애니메이션 이름을 바꾸면 다음 굽기에서 그 애니메이션의 이름을 제자리에서 바꿉니다(이 이름을 쓰는 씬 오브젝트·코드는 직접 고침).
- Sprite Editor 에서 이미 나눈 텍스처(Sprite Mode = Multiple)를 놓으면 "이미 나눈 스프라이트 그대로 쓰기" 가 기본입니다. 굽지 않고 그 스프라이트(이름 순, Sprite Editor 의 피벗)를 그대로 프레임으로 쓰므로 스프라이트 참조가 바뀌지 않으며, 이름 끝 숫자를 뗀 묶음으로 기본 애니메이션(FPS 10, 반복)을 만듭니다. 나누기를 바꾼 뒤에는 `시트 설정` 의 `다시 읽기` 를 누릅니다. 격자 시트로 바꿔 다시 굽게 할 수도 있습니다. 메뉴: 텍스처 우클릭 `Create > Cocoa > Lib > Sprite Sheet from Sliced Texture`.
- 폴더·파일 목록 시트에도 GIF·격자 시트를 더할 수 있습니다. 애니메이션·프레임 이름이 겹치면 굽지 않고 시트 설정에 이유를 보여 줍니다.
- 구운 텍스처에는 임포터 표시가 남아, 원본 폴더 안에 시트를 저장해도 다른 시트의 결과가 원본으로 섞이지 않습니다.
- 폴더·파일 목록으로 만든 시트에는 이름 끝 숫자를 뗀 묶음(run_01, run_02 → run)으로 기본 애니메이션을 만들어 둡니다.
- 시트 하나에 원본을 여러 개 합칠 수 있습니다(`시트 설정` 의 `추가 원본`, 또는 시트를 연 채 폴더·JSON·나눈 텍스처를 창에 끌어다 놓고 `이 시트의 원본으로 추가`). 아래 "여러 원본" 을 보세요.
- 메뉴로도 만들 수 있습니다: 폴더·JSON·GIF(여러 개 선택 가능)를 우클릭해 `Create > Cocoa > Lib > Sprite Sheet from Folder` / `Sprite Sheet from JSON` / `Sprite Sheet from GIF`, 시트를 우클릭해 `Sprite Timeline for Sheet`. 컴포넌트를 직접 붙일 때는 월드에 `SpriteSheetAnimator`, UI 에 `SpriteSheetGraphic` 을 붙이고 시트를 지정합니다.

- 재생 상태(`SpriteAnimationState`)는 렌더러와 분리돼 있고, 애니메이터마다 Update 를 두지 않고 티커 하나가 LateUpdate 에서 모두 진행합니다.
- 프레임이 한 번에 여러 칸을 지나쳐도 사이 칸의 이벤트를 시간 순서대로 한 번씩 보냅니다. 앱 복귀 직후처럼 반복이 많이 밀리면 오래된 바퀴의 이벤트는 건너뜁니다.
- 같은 트랙을 덮어쓰면 Interrupted, 컴포넌트가 꺼지거나 풀에 반납되면 OwnerInactive 로 끝나 이전 콜백이 재사용된 오브젝트를 건드리지 않습니다.
- 콜백 등록과 호출에 힙 할당이 없습니다. 매 프레임 거는 콜백은 델리게이트를 필드에 담아 두고 넘기면 호출하는 쪽 할당도 없습니다.
- 시트를 다시 굽거나 가져와도 같은 이름의 프레임, 스프라이트 참조, 기준점, 이벤트가 유지됩니다.
- `[SpriteAnimationName]` 칸은 시트의 애니메이션 드롭다운으로 표시되고, 이름 상수 생성도 지원합니다.

**여러 원본: 시트 하나에 JSON·폴더·나눈 텍스처를 합치기**

시트 설정의 원본 칸이 첫 원본이고, `추가 원본` 목록에 원본을 더 둘 수 있습니다. 원본마다 종류(폴더, 이미지 여러 장, GIF·격자, 나눈 텍스처, Aseprite·TexturePacker JSON)는 첫 원본과 같은 선택지입니다. 프레임이 한 텍스처(예: 4096x4096)에 다 들어가지 않을 때 JSON 을 나눠 내보내거나, 다른 도구에서 만든 재료를 한 시트에 모을 때 씁니다.

- 굽기: 원본 순서로 프레임을 이어 붙입니다(원본 안에서는 그 종류의 예전 순서). JSON 은 다시 배치하지 않고 JSON 마다의 텍스처를 시트 페이지로 더하고, 폴더·파일·GIF·격자는 예전처럼 잘라 내기·중복 제거 뒤 모두 함께 이 시트의 텍스처에 배치하며, 나눈 텍스처는 그 스프라이트를 그대로 씁니다. 피벗·PPU·배치·도트 설정은 시트 하나의 것을 모든 원본에 씁니다.
- 이름: 프레임 이름이나 원본이 만드는 애니메이션 이름(JSON 태그, GIF·격자 애니메이션)이 원본끼리 겹치면 굽지 않고 "프레임 이름 'x' 이 원본 1 (JSON 'a.json') 와 원본 2 (…) 에서 겹칩니다" 처럼 알립니다.
- 태그·슬라이스는 JSON 마다 자기 프레임 번호 기준입니다. 가져오기가 만든 애니메이션 기록(`importedClips`, GIF·격자의 `generatedClips`)은 원본마다 따로 남아, 한 원본의 태그가 사라지면 그 애니메이션만 지우고 다른 원본의 애니메이션은 건드리지 않습니다. 원본을 빼면 그 원본이 만든 애니메이션을 함께 지울지 묻습니다.
- TexturePacker Multipack: JSON 의 `meta.related_multi_packs` 를 따라가 함께 내보낸 JSON 과 텍스처를 모두 가져옵니다(첫 원본, 추가 원본 모두. 따라간 JSON 의 related 는 다시 따라가지 않음).
- 다시 굽기 필요 판단(요약)에는 원본마다의 파일과 의존 해시가 들어가고, 시트 다시 굽기·가져오기, 타임라인 창의 `시트 다시 굽기`, 구운 텍스처를 원본에서 빼는 규칙이 모든 원본에 같게 적용됩니다. 추가 원본이 없으면(빈 항목만 있어도) 예전과 똑같이 굽고 요약 값도 글자까지 같습니다.
- 시트 설정에 원본마다 종류와 마지막 굽기의 프레임 수를 보여 줍니다. 추가 원본을 모두 빼고 다시 굽거나 가져오면 그때 구운 이 시트의 텍스처를 지우고 한 원본 시트로 돌아갑니다.

**스킨: 같은 애니메이션을 다른 그림으로 갈아입히기**

애니메이션 이름과 재생 코드는 그대로 두고 그림만 바꿉니다(색 바꾸기, 부품 덧씌우기, 통째 다른 그림).

```csharp
_animator.SwapSheet(_pinkSkin);   //== idle 2.3 초 지점이면 새 시트의 2.3 초 그림부터 이어집니다. 핸들과 콜백도 그대로.
```

- `SwapSheet(sheet)`(`SpriteAnimatorBase`, `SpriteAnimationState`): 트랙마다 지금 애니메이션과 경과 시간을 유지하고 새 시트의 같은 이름으로 이어 그립니다. 바꾼 시각까지 보낸 이벤트는 다시 보내지 않습니다. 새 시트에 그 이름이 없는 트랙만 Interrupted 로 끝나고(큐의 없는 이름은 그 항목만), 끝나서 마지막 프레임만 보이던 트랙은 같은 이름의 프레임을 보여 줍니다. 끊긴 트랙 수를 돌려줍니다. 기존 `Sheet` 교체(모두 끊고 비우기)는 그대로입니다.
- 길이가 다르면 `SpriteAnimationState.FoldSwapTime` 규칙으로 접습니다: 반복이면 돈 바퀴 수는 유지하고 바퀴 안 위치를 새 길이로 나눈 나머지로, 반복이 아니면 새 길이로 자릅니다. 스킨 시트끼리는 길이가 같다는 전제이며, 다르면 접힌 지점 뒤의 이벤트가 한 번 더 나올 수 있습니다.
- Update 도중(이벤트·시작·반복·종료 콜백 안)에 부르면 그 자리에서 바꾸지 않고 -1 을 돌려준 뒤(`State.HasPendingSwap`), 그 Update 가 끝날 때 바꿉니다. 여러 번 부르면 마지막 것만 적용하고, 그 사이 `Sheet` 에 대입하면(지금 시트를 다시 대입해도) 미룬 교체는 취소됩니다. 미루는 동안 애니메이터의 `Sheet`·`HasClip` 은 이전 시트 기준이며, 실제로 바뀔 때(`SpriteAnimationState.SheetSwapped`) 함께 바뀝니다.
- 반복 애니메이션 뒤에 지연을 둔 대기열이 있어 넘어갈 시각이 정해져 있으면, 그 시각을 바퀴 수 기준으로 새 길이에 옮깁니다(길이가 같으면 그대로).
- 새 시트를 처음 그릴 때 이름 찾기·재생용 시간표를 만드는 비용이 한 번 듭니다. 눈에 띄면 로딩 때 `sheet.Prewarm()` 을 불러 미리 만들어 두세요.
- 색 바꾸기 스킨은 `Create > Cocoa > Lib > Sprite Sheet Variant` 로 만든 변형 에셋이 굽습니다. 원본 시트와 `결과 시트 만들기` 로 만든 빈 시트를 지정하고 색 바꾸기 규칙을 넣은 뒤 `굽기` 합니다. 결과 시트의 프레임·애니메이션 이름, 피벗, 기준점, 길이, 이벤트는 원본과 같고, 텍스처는 원본과 같은 크기·같은 자리라 크기와 피벗이 픽셀 단위로 같습니다. 결과 텍스처의 임포트 설정(필터, 압축 등)은 원본을 따릅니다.
- 규칙: 색 대응표(from → to, RGB 만 비교하고 알파는 원본 유지, 허용 오차 기본 0), 프레임 이름 패턴(쉼표로 여럿, `*` `?`, `!` 로 빼기), 영역(피벗 기준 픽셀 사각형, 포함·제외, 영역마다 프레임 패턴). 포함 영역이 하나라도 있는 규칙은 포함 영역 안만 바꾸며, 그 프레임에 맞는 포함 영역이 없으면 그 프레임은 바꾸지 않습니다(프레임 전체로 넓히지 않음. 프레임마다 다른 영역을 줄 때 빠진 프레임이 통째로 바뀌는 일을 막음). 한 픽셀에는 위에서부터 처음 맞는 규칙 하나만 적용하고, 판단은 언제나 원본 색으로 합니다. 머리카락처럼 같은 색을 쓰는 다른 부위는 제외 영역으로 뺍니다.
- 인스펙터에서 원본 시트에 쓰인 색을 많이 쓰인 순으로 보고 눌러서 대응표에 더하거나, `7cb4d2>f2a0c0, 77a4ce>e890b8` 처럼 16 진수 쌍을 한꺼번에 넣을 수 있습니다. 미리보기는 원본과 결과를 나란히 보여 주고 고른 규칙의 영역을 겹쳐 그립니다.
- 원본 시트를 다시 굽거나 가져오면 변형도 자동으로 다시 굽습니다(원본 텍스처 내용이 바뀐 것도 알아챔). 결과 시트의 굽기 버튼을 눌러도 변형 에셋을 굽습니다.
- 결과 시트를 바꿀 때 이전 결과를 남겨 두면 더는 관리하지 않으며, 그 스프라이트는 변형 에셋의 하위 에셋이라 다음 굽기에서 바뀌거나 사라질 수 있습니다.

**타임라인과 함께 쓰는 스킨 흐름**

타임라인(Sprite Timeline)으로 만든 애니메이션도 스킨 시트에 들어가게 하려면, 타임라인을 기본 시트에 굽고 그 시트를 원본으로 하는 변형 에셋을 둡니다.

1. 재료 시트(예: `Neko_parts`)에 타임라인 에셋을 굽습니다. 타임라인 결과(`idle`, `groom_paw` 등)가 재료 시트에 들어갑니다.
2. 같은 시트를 `Source` 로 하는 변형 에셋을 만들고 색 규칙을 넣어 굽습니다. 변형은 원본 시트의 타임라인 결과 프레임·애니메이션까지 색만 바꿔 결과 시트에 옮깁니다(`Include Timeline Outputs`, 새 에셋은 기본 켬. 이미 저장된 에셋의 값은 그대로).
3. 실행 중에는 `animator.SwapSheet(스킨 시트)` 로 갈아입힙니다.

- 타임라인을 다시 구우면 그 시트를 원본으로 쓰는 변형도 이어서 다시 굽고, 원본 시트를 다시 가져오면 "시트 → 타임라인 → 변형" 순서로 한 번에 다시 굽습니다(`SpriteSheetRebakeChain`, 한 번이라도 구운 것만). 같은 시트는 줄에 한 번만 들어가고, 한 연쇄에서 같은 시트를 4 번 넘게 처리하면 순환으로 보고 멈춥니다.
- `Include Timeline Outputs` 를 끄면 원본 시트의 타임라인 결과와, 그 결과 프레임을 칸에 쓰는 애니메이션을 옮기지 않고 경고합니다.
- 타임라인 에셋을 복제하면 물려받은 기록을 버리고 자동으로 굽지 않습니다(원본과 같은 시트에서 이름이 충돌하므로). 시트나 타임라인 이름을 바꾼 뒤 구우세요.

**Spine 과 같은 코드로 재생하기**

`SpineAnimator` 와 스프라이트 애니메이터는 공통 계약 `IAnimationPlayer` 를 구현합니다. 게임 코드가 이 계약만 알면 캐릭터를 Spine 에서 스프라이트 시트로 바꿔도 재생 코드를 고치지 않아도 됩니다. 결과는 `AnimationEndReason` 으로 통일되고, `SpineHandle`·`SpriteAnimHandle` 은 `AnimationHandle` 로 바로 바뀝니다.

```csharp
IAnimationPlayer player = GetComponent<SpriteSheetAnimator>();   //== 또는 new SpineAnimator(skeletonAnimation)
player.Play("attack").OnEvent("hit", Hit).OnComplete(ReturnToIdle);
```

### Desktop (Windows)

"데스크톱 펫" 처럼 바탕 화면 위에 캐릭터만 떠 있는 앱을 만듭니다. 투명 창, 클릭 통과, 끌기와 위치 기억, 트레이 아이콘과 메뉴, Windows 시작 시 자동 실행을 제공합니다. 실제 창 제어는 Windows 플레이어(에디터 제외)에서만 하고, 그 밖에서는 아무 것도 하지 않는 호스트로 돌아 같은 코드가 어디서나 컴파일됩니다.

**시작하기**

1. `GameObject > Cocoa > Lib > Desktop Pet Setup` — `DesktopWindow` 오브젝트를 만들고 메인 카메라를 투명 배경(Solid Color, 알파 0)·직교·HDR 끔으로 맞춥니다. 원하면 `SpriteSheetAnimator` + `DesktopDragHandle` 캐릭터 자리 표시자도 만듭니다(실행 취소 한 번으로 모두 되돌림).
2. `Cocoa > Lib > Desktop > 프로젝트 설정 점검` (또는 `DesktopWindow` 인스펙터) — 아래 필수 설정을 점검하고 `필수 항목 고치기` 로 맞춥니다. 이 버튼은 확인 없이 고칠 수 있는 필수 항목만 고칩니다. 그래픽 API 변경(에디터 재시작을 부를 수 있어 확인을 받음)과 권장 항목은 항목마다 `고치기` 로 고칩니다.
3. Windows 로 빌드해 실행합니다. 에디터에서는 게임 뷰 위 오버레이(초록 테두리 = 클릭 받음, 회색 = 통과)로 판정을 확인합니다.

**필수 설정** (점검 도구가 확인)

| 설정 | 값 | 이유 |
|---|---|---|
| Player > Resolution > Use DXGI flip model swapchain for D3D11 | 끔 | 플립 모델 스왑체인은 DWM 알파 합성을 하지 않아 배경이 검게 나옵니다. |
| Player > Resolution > Fullscreen Mode | Windowed | 전체 화면은 창 뒤를 비출 수 없습니다. |
| Player > Resolution > Run In Background | 켬 | 펫은 대부분 포커스 없이 돕니다. 꺼져 있으면 애니메이션과 클릭 통과 판정이 멈춥니다. 실제 창을 다룰 때는 `DesktopWindow` 가 실행 중 `Application.runInBackground` 를 강제로 켭니다. |
| Player > Other Settings > Graphics APIs for Windows (x64) | Direct3D11 이 첫 번째(자동 끔) | D3D12·Vulkan 은 플립 모델만 씁니다. x86 빌드 지원이 설치돼 있으면 x86 도 같은 설정을 권장 항목으로 보여 줍니다. |
| 카메라 | Solid Color, 배경 알파 0 | 투명한 곳은 알파 0 이어야 비치고, 클릭 통과 판정도 이 알파를 읽습니다. |
| URP 에셋 HDR | 끔 | 기본 HDR 버퍼(R11G11B10)에는 알파가 없습니다. |

권장: Resizable Window 켬(창 크기 변경을 유니티가 따라감), Allow Fullscreen Switch 끔(Alt+Enter 방지), Force Single Instance 켬, URP 후처리를 쓰면 Alpha Processing 켬, 카메라 HDR 끔.

**동작 방식**

- 투명: 창 스타일을 `WS_POPUP` 으로 바꿔 테두리를 없애고, DWM 에 클라이언트 전체 알파 합성을 켜고(`DwmEnableBlurBehindWindow` 빈 영역, 또는 `DwmExtendFrameIntoClientArea(-1)` 선택), `WS_EX_LAYERED` + `SetLayeredWindowAttributes` 로 창 불투명도를 씁니다. 처음 적용은 시작 몇 프레임 뒤에 하고, 최소화 복원·포커스 복귀·DWM 합성 재개·창 핸들 재획득·끌기 종료·크기 변경 뒤에 다시 적용합니다.
- 클릭 통과: 커서가 움직였거나 0.15 초가 지났을 때 등록된 히트 테스터에 묻고, 하나라도 Hit 이면 클릭을 받고 모두 Miss 면 `WS_EX_TRANSPARENT` 를 켭니다(바뀔 때만 씀). 끌기 중, 일시 정지·최소화 중, 컴포넌트가 꺼진 동안에는 멈추고 클릭을 받는 상태로 둡니다. 주 버튼이 눌린 동안에는 어느 쪽으로도 상태를 바꾸지 않습니다(다른 창에서 끄는 중, 펫을 누른 채 밖으로 나감). 활성 테스터가 하나도 없으면 창이 클릭을 받는 상태로 두고 한 번 경고합니다(영원히 클릭 통과가 되는 것을 막음). Overlay 모드는 판정 최소 간격을 기본 0.05 초로 둡니다(`Overlay Min Evaluate Interval`). 픽셀 테스터가 판정마다 모니터 크기 화면을 GPU 에서 복사하기 때문입니다.
  - `PixelAlphaHitTester`(기본): 판정이 필요한 프레임 끝에만 `ScreenCapture.CaptureScreenshotIntoRenderTexture` 로 화면을 복사하고 `AsyncGPUReadback` 으로 커서 둘레 9×9 블록을 읽습니다. Overlay UI 까지 보이는 그대로라 Built-in 과 URP 에서 같게 동작하고, 결과는 1~2 프레임 뒤에 옵니다(그 사이 상태 유지). 결과가 도착하고 3 프레임 안에 커서가 블록 안에 있으면 그 픽셀 값으로 답해, 커서가 계속 움직여도 판정이 나옵니다. 10 프레임 안에 돌아오지 않은 읽기는 버리고 다시 복사합니다. `SystemInfo.graphicsUVStartsAtTop` 이면 줄을 뒤집어 읽습니다(동기 대체 경로 ReadPixels 는 뒤집지 않음). 읽는 동안 커서가 블록 밖으로 나가면 기다리지 않고 버린 뒤 새로 복사합니다. 에디터 판정 오버레이는 지금 커서와 마지막 판정 지점 둘레(읽는 블록 + 여유)에 아무 것도 그리지 않아 판정에 섞이지 않습니다.
  - `Collider2DHitTester`: 커서 아래 2D 콜라이더(즉시 응답, 클릭 영역을 따로 정할 때).
  - `UiRaycastHitTester`(`CocoaLib.Desktop.UI`): uGUI 레이캐스트. 알파가 문턱 미만인 그래픽은 건너뛰고, `DesktopClickThroughBlocker` 가 붙은 UI 는 알파와 상관없이 클릭을 받습니다.
  - 직접 만들려면 `DesktopHitTesterBehaviour` 를 상속하거나 `IDesktopHitTester` 를 구현해 `DesktopHitTesters.Add` 합니다. `Pending` 을 돌려주면 현재 상태를 유지합니다.
- 창 모드(`DesktopWindowSettings.mode`)
  - `CharacterWindow`: 캐릭터 크기의 작은 창(`Character Window Size`)이 끌면 움직입니다. 가볍습니다.
  - `Overlay`: 주 모니터, 지정 모니터, 가상 데스크톱 전체를 덮는 창 안에서 `Overlay Drag Target` 이 월드 공간에서 움직입니다. 모니터 구성이 바뀌면 영역을 다시 잡습니다. 모니터를 꽉 채운 창은 셸이 전체 화면 앱으로 볼 수 있어 기본으로 아래 1 픽셀을 비웁니다.
  - 끌기 계산(커서 이동 → 가장자리 붙이기 → 영역 안으로)은 두 모드가 같고, 결과를 창 위치에 쓰는지 Transform 에 쓰는지만 다릅니다.
- 끌기: `DesktopDragHandle` 을 캐릭터에 붙이면, 클릭을 받는 상태에서 캐릭터를 누르고 4 픽셀(배율 반영) 넘게 움직일 때 끌기가 시작됩니다. 그보다 적게 움직이고 놓으면 `Clicked`. 코드로는 `DesktopWindow.Current.BeginDrag(target)`. 버튼과 커서는 운영체제에서 직접 읽어 입력 설정과 무관합니다. 놓을 때 화면 가장자리와 작업 영역(작업 표시줄 위쪽)에 배율에 맞춘 거리 안이면 붙습니다. CharacterWindow 에서 창보다 캐릭터가 작으면 `Content Bounds` 에 캐릭터 Transform 을 넣어, 투명한 창 여백이 아니라 캐릭터 렌더러 경계가 붙게 하세요. 화면 밖이나 모니터 사이 빈 곳에 놓으면 가장 가까운 모니터 작업 영역 안으로 밀어 넣습니다.
- 위치 기억: 모니터 배치(사각형과 DPI)마다 위치를 따로 기억합니다. 노트북을 외부 모니터에서 떼었다 다시 붙이면 그 배치의 위치로 돌아갑니다. 기억한 위치가 보이지 않으면 보이는 모니터 안으로, 그것도 없으면 주 모니터 아래 가운데로 옮깁니다. Overlay 위치는 대상 하나(`RememberedOverlayTarget`)만 기억합니다. 대상은 `Overlay Drag Target`, 없으면 마지막으로 끈 대상, 그것도 없으면 씬의 첫 `DesktopDragHandle` 대상입니다. 시작할 때 확실히 복원하려면 `Overlay Drag Target` 을 지정하세요. 트레이의 `위치 초기화`(또는 `ResetPosition()`)는 주 모니터 기본 자리로 되돌립니다.
- 배치 완료: 창 배치(크기·위치 적용, 스타일 재적용, Overlay 기억 대상 복원)가 끝날 때마다 `LayoutCompleted` 가 옵니다. 처음 적용, 모니터 배치 변경, 모드·영역·창 크기 같은 설정 변경 모두입니다. 배치가 끝나기 전에 다른 배치가 시작되면 마지막 배치만 알립니다. 늦게 구독했다면 `IsLayoutReady`(처음 배치가 끝났고 지금 배치 중이 아님)로 확인하세요. 에디터 모의와 다른 플랫폼에서도 같은 순서로 오며, 이때는 배치가 바로 끝나므로 설정을 바꾼 호출 안에서 옵니다. 캐릭터를 작업 영역 기준으로 세우는 코드는 여기서 부르면 됩니다.
- 트레이: 전용 백그라운드 스레드의 메시지 루프가 아이콘과 메뉴를 띄웁니다(메뉴가 떠 있어도 게임이 멈추지 않음). 메인 스레드는 0.25 초마다 항목의 체크·활성 함수를 평가해 바뀌었을 때만 메뉴 사본을 넘기고, 클릭은 다음 프레임 메인 스레드에서 실행합니다. 탐색기가 다시 시작되면 아이콘을 다시 등록하고, 종료 때 아이콘을 지웁니다.
- 자동 실행: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 에 따옴표로 감싼 실행 파일 경로를 씁니다(관리자 권한 불필요). 시작할 때 저장본을 실제로 읽었으면 설정에 맞춰 다시 써서 앱을 옮겨도 경로가 맞습니다. 저장을 켠 상태에서 저장본이 전혀 없는 진짜 첫 실행이면 인스펙터 기본값이 켬일 때만 등록합니다(끔이면 설치 프로그램이 등록한 값을 지우지 않도록 레지스트리를 따름). 저장을 껐거나 저장본이 손상됐으면 레지스트리를 지우지 않고 그 상태를 설정으로 읽어 옵니다. 제품 이름(값 이름)이 바뀌면 예전 이름의 값을 지웁니다. 레지스트리에 쓰지 못하면 설정을 바꾸지 않고 경고합니다. `DesktopStartup.Arguments` 는 따옴표 없이 그대로 붙습니다.
- 설정 저장: `DesktopWindowSettings` 는 전용 `SaveManager` + `PlayerPrefsSaveStorage("Cocoa.Lib.Desktop.")` 에 저장됩니다. 에디터에서는 기본으로 저장본을 쓰지 않아(`Persist In Editor`) 인스펙터 값으로 시작합니다.

```csharp
DesktopWindow window = DesktopWindow.Current;
window.SetAlwaysOnTop(true);
window.SetOpacity(0.8f);
window.SetMode(DesktopWindowMode.Overlay);
window.SettingsChanged += settings => Debug.Log(settings.opacity);
window.ClickThroughChanged += clickThrough => { };

// 배치가 끝난 뒤 캐릭터 위치 잡기 (이미 끝났으면 바로)
if (window.IsLayoutReady) PlaceCharacter();
window.LayoutCompleted += PlaceCharacter;

// 트레이 메뉴 (내장 항목: 항상 위, 작업 표시줄에 표시, 클릭 통과, 불투명도, 위치 초기화, Windows 시작 시 실행, 종료)
DesktopTray.AddItem("인사하기", () => character.Play("Wave"));
DesktopTray.AddItem("음소거", ToggleMute, isChecked: () => isMuted);
DesktopTrayItem size = DesktopTray.AddSubmenu("크기");
size.AddItem("작게", () => window.CharacterWindowSize = new Vector2Int(128, 128));
DesktopTray.AddSeparator();

// 자동 실행
DesktopStartup.Arguments = "--startup";
window.SetLaunchOnStartup(true);

// 작업 표시줄 위에 캐릭터 세우기 (Overlay)
if (DesktopSpace.TryGetWindowMonitor(out DesktopMonitor monitor))
{
    Rect work = DesktopSpace.GetWorkAreaWorld(monitor);
    character.position = new Vector3(character.position.x, work.yMin, 0f);
}
```

- 내장 트레이 문구는 인스펙터 `Tray Labels` 또는 `SetTrayLabels` 로 바꾸며, 비운 항목은 빠집니다. 작업 표시줄 숨김은 트레이 아이콘이 있을 때만 적용합니다(돌아올 길이 없어지므로). 아이콘 등록이 실패하면(로그인 직후 탐색기 미준비 등) 2 초 간격으로 10 번 다시 시도하고, 끝내 실패하면 작업 표시줄 버튼을 다시 보이게 합니다. 이전 메시지 스레드가 아직 정리 중이라 새로 시작하지 못할 때도 같게 처리하고 2 초마다 다시 시작해 봅니다. 트레이 클릭은 `DesktopTray` 가 만든 숨은 컴포넌트가 처리하므로 `DesktopWindow` 를 꺼도 메뉴가 동작합니다.
- 실행 중 설정은 `DesktopWindow` 가 초기화(Awake)된 뒤에만 `Set*` 메서드로 바꿀 수 있습니다. 그 전 호출은 경고 후 무시합니다(기본값은 인스펙터에서).
- 씬마다 하나만 둡니다. 씬을 넘어 유지하려면 `Persist Across Scenes` 를 켜세요(기본 끔: 씬을 다시 불러올 때마다 사본이 생기는 것을 막음).
- 에디터는 에디터 창을 절대 건드리지 않습니다. 게임 뷰를 창으로, 현재 해상도 크기의 모니터 하나(아래 48 픽셀은 작업 표시줄)를 가정해 판정·끌기·붙이기를 시험하고, 인스펙터에서 트레이 메뉴 항목을 눌러 볼 수 있습니다.
- 지원: Windows 10 이상 x64(IL2CPP, Mono). macOS·Linux 는 아직 지원하지 않습니다.

### Addressables (선택)

Addressables 로드를 참조 카운트로 관리하는 계층입니다.

```csharp
Sprite icon = await AssetLoader.Default.LoadAsync<Sprite>("icon_gold");
//== 사용이 끝나면 같은 키로 한 번 해제합니다. 마지막 참조가 풀릴 때 실제로 언로드됩니다.
AssetLoader.Default.Release<Sprite>("icon_gold");
```

- `AssetLoader`: 같은 에셋을 여러 곳에서 요청해도 핸들은 하나. 로드 중인 키에 대한 요청은 같은 로드를 함께 기다립니다. `ReleaseAll` 이 올리는 세대 값으로 늦게 도착한 해제가 새 항목을 건드리지 않게 합니다.
- `AssetGroupManager`: 씬이나 컨텐츠 단위 그룹으로 묶어 `ReleaseGroup` 한 번으로 정리합니다.
- `ResourceHandler`: async/await 없이 콜백으로 받는 로드 API.
- `FactoryLoader<T>`, `AddressableSoundLoader`: 로드한 프리팹과 클립을 `Factory`, `SoundManager` 에 등록하고, 해제할 때 자신이 등록한 것만 정확히 걷어냅니다.

### Network (선택)

요청 하나를 인증 → 전송 → 분류 → 재시도 순서로 처리하는 HTTP 파이프라인입니다. UI 를 띄우거나 앱을 종료하지 않고, 실패는 결과와 이벤트로만 알립니다.

```csharp
NetworkResult<Profile> result = await client.SendAsync<Profile>(
    NetworkRequest.Post("/shop/purchase", receipt).WithTimeout(20).WithRetry(RetryPolicy.None));

result.OnSuccess(Apply)
      .OnFailure(error => ShowRejected(error))   //== 서버가 거부 (4xx)
      .OnError(error => ShowRetry(error));       //== 통신 문제 (오프라인, 타임아웃, 5xx)
```

- `RetryPolicy`: 오프라인, 타임아웃, 연결 오류, 5xx 만 지수 백오프 + jitter 로 재시도합니다.
- `JwtAuthProvider`: 만료가 가까운 토큰을 보내기 전에 갱신하고, 401 은 한 번 갱신한 뒤 재전송합니다. 동시에 받은 401 은 갱신 한 번으로 합치고, 로그인과 로그아웃 시 진행 중인 갱신을 무효화해 늦게 끝난 갱신이 세션을 되살리지 않게 합니다.
- `ReachabilityMonitor`: 요청은 확인 없이 바로 보내고, 마지막 상태가 오프라인일 때만 보내기 전에, 연결 오류나 타임아웃이 났을 때 HEAD 요청으로 온라인을 확인합니다. 확인은 짧게 캐시하고 동시 확인은 하나로 합치며, 서버 응답을 받으면 `IReachabilityFeedback` 으로 온라인임을 알립니다.
- `ITransport`: 송수신만 맡는 계층을 분리해 테스트용 가짜 전송으로 바꿔 넣을 수 있습니다.

### Push (선택)

푸시 SDK, 토큰 전송, 포그라운드 로컬 알림, 토픽별 정책을 조립하는 계층입니다. SDK 와 알림 패키지는 각각 별도 어셈블리라 쓰는 것만 컴파일됩니다.

```csharp
//== 꺼진 앱을 알림으로 실행하면 초기화 도중에 메시지가 오므로 구독을 먼저 합니다.
PushManager.Default.NotificationOpened += message => Route(message.GetData("screen"));

bool isReady = await PushManager.Default.InitializeAsync(new PushManager.Config
{
    Provider = new FirebaseMessagingProvider(),
    LocalNotifier = new UnityLocalNotifier("알림", "게임 알림"),
    TokenSink = new NetworkClientTokenSink(client, "/push/register"),
});
```

- `PushManager`: 초기화 성공 여부를 돌려주고, 동시 호출은 결과를 함께 받습니다. 구독자가 없을 때 도착한 알림 열기 메시지는 보관해 `TryConsumeOpenedMessage` 로 꺼낼 수 있습니다. 로그인 뒤에는 `ResendTokenAsync` 로 토큰을 다시 보냅니다.
- `FirebaseMessagingProvider` (`CocoaLib.Push.Firebase`): 알림을 눌러 들어온 메시지를 구분하고, SDK 이벤트가 다른 스레드에서 오면 메인 스레드로 넘깁니다. Firebase 는 권한 요청 결과를 알려주지 않아 `Unknown` 을 돌려줍니다.
- `UnityLocalNotifier` (`CocoaLib.Push.MobileNotifications`): 포그라운드에서 받은 푸시를 Unity Mobile Notifications 로 띄웁니다.
- `NetworkClientTokenSink` (`CocoaLib.Push.Network`): 토큰을 `INetworkClient` 로 등록합니다. 같은 토큰은 다시 보내지 않고, 늦게 끝난 옛 토큰이 최신 기록을 덮지 않습니다.

### Spine (선택)

Spine 재생을 핸들로 추적해, 콜백이 오지 않는 경우를 결과로 바꿔 알려주는 계층입니다.

```csharp
_animator = new SpineAnimator(skeletonAnimation, () => !IsReturned);

_animator.Play("attack")
    .OnEvent("hit", ApplyDamage)
    .OnEnd(result => { if (result == SpinePlayResult.Completed) ReturnToIdle(); });
```

- 같은 트랙을 덮어쓰면 Interrupted, 대상이 꺼지거나 풀에 반납되면 OwnerInactive, 없는 애니메이션은 AnimationNotFound 로 끝납니다. 끝나지 않는 대기가 생기지 않습니다.
- 애니메이션에 없는 이벤트에 콜백을 걸면 등록하는 자리에서 그 애니메이션의 이벤트 목록과 함께 경고합니다(개발 빌드).
- 재생을 시작하는 도중 이전 재생의 콜백이 다시 Play 를 불러도, 새 재생을 TrackEntry 에 연결한 뒤에 콜백을 불러 추적이 끊기지 않습니다.
- `SpineAdapter` 로 SkeletonAnimation 과 SkeletonGraphic 을 같은 방식으로 다루며, 렌더링과 애니메이션이 분리된 Spine 4.3 도 지원합니다.
- 공통 계약 `IAnimationPlayer` 를 구현해 스프라이트 시트 애니메이터와 같은 코드로 재생할 수 있습니다.
- SkeletonDataAsset 을 Addressables 로 불러올 때는 `AssetGroupManager.Load<SkeletonDataAsset>(key, onLoaded, group)` 를 그대로 씁니다.

### Ads (선택)

여러 광고 SDK 를 우선순위대로 묶어 보여 주고, 결과를 콜백 대신 `AdResult` 로 돌려주는 계층입니다.

```csharp
AdManager ads = AdManager.Default;
ads.AddProvider(new AppLovinMaxProvider(rewardedAdUnitId));
ads.SetCooldown("stage_reward", TimeSpan.FromSeconds(60));
ads.TimeProvider = serverTimeAnchor;   //== 기기 시계를 돌려 대기 시간을 건너뛰지 못하게 합니다.
await ads.InitializeAsync();

AdResult result = await ads.ShowRewardedAsync("stage_reward");
if (result.ShouldGrantReward) { GiveReward(); }
```

- 준비된 공급자 중 먼저 추가한 것부터 고르고, 하나가 광고를 못 받아 오면 다음 공급자로 넘어갑니다.
- 보상은 `ShouldGrantReward` 가 true 일 때만 줍니다. 끝까지 보지 않고 닫은 광고, 시간 초과, 실패는 보상이 없고, 광고 제거 상태(`IsAdFree`)의 보상형 요청은 광고 없이 보상을 줍니다.
- 배치 위치별 대기 시간은 저장소에 남아 재실행 뒤에도 이어집니다. `RequireTrustedTime` 을 켜면 서버 시각이 없는 동안 대기 시간이 있는 배치 위치를 막습니다.
- 광고가 화면에 뜬 뒤에는 취소해도 결과를 끝까지 기다려 이미 본 광고의 보상이 사라지지 않습니다. 결과가 오지 않으면 포그라운드 시간만 세어 `ShowTimeout` 뒤 Timeout 으로 끝냅니다.
- `AppLovinMaxProvider` (`CocoaLib.Ads.AppLovin`): 광고 단위별 로드 재시도, 닫힌 뒤 늦게 오는 보상 이벤트 대기, 자신의 광고 단위 매출만 `RevenuePaid` 로 넘깁니다.
- `SimulatedAdProvider`: SDK 없이 보상, 닫힘, NotReady 흐름을 확인하는 테스트용 공급자입니다.

### Localization (선택)

Unity Localization(1.5 이상) 위에서 초기화, 언어 결정과 전환, 진행률, 문자열 조회를 `Localizer` 한곳에서 다룹니다. UniTask 가 있으면 `UniTask`, 없으면 `Task` 를 반환해 외부 라이브러리 없이도 씁니다.

**조회 모드 고르기**

메뉴 `Cocoa > Lib > Localization > 조회 모드` 에서 둘 중 하나를 고릅니다(정의 기호 `COCOALIB_LOCALIZATION_PRELOAD` 를 모든 빌드 대상에 켜고 끔). 켜진 모드의 함수만 컴파일되므로, 모드를 바꾸면 남은 호출이 컴파일 오류로 드러나 동기와 비동기 조회가 섞이지 않습니다.

| | 미리 캐싱 (동기 조회) | 필요할 때 조회 (비동기 조회, 기본) |
|---|---|---|
| 조회 함수 | `Get`, `TryGet`, `Format`, `Contains` | `GetAsync`, `FormatAsync` |
| 동작 | 초기화·전환 때 테이블 전체를 사전으로 펼침 | 필요한 순간 StringDatabase 에 묻고 결과를 캐시 |
| 맞는 곳 | 작고 자주 쓰는 UI 문구, await 없이 그려야 하는 코드 | 큰 테이블, 메모리와 시작 시간을 아낄 때 |

```csharp
// 부트 씬
LocalizedFonts.Initialize(fontSettings, new AddressablesFontGroupLoader());   //== 언어별 폰트(선택), Localizer 보다 먼저
await Localizer.InitializeAsync(new LocalizationOptions { FallbackCode = "en" },
    new Progress<LocalizationProgress>(p => loadingBar.value = p.Value));

// 미리 캐싱 모드
titleText.text = Localizer.Get("UI", "title");
goldText.text = Localizer.Format("UI", "gold_format", gold);

// 필요할 때 조회 모드
titleText.text = await Localizer.GetAsync("UI", "title");

// 설정 화면
bool changed = await Localizer.SetLanguageAsync("ja");
```

- 시작 언어는 저장된 선택 → 기기 언어 → `FallbackCode` → 첫 Locale 순서로 정하고, `LanguageMatcher` 가 지역 변형(zh-CN → zh-Hans, pt-PT → pt-BR 등)을 사용 가능한 코드에 맞춥니다.
- 진행률은 단계(`LocalizationStage`)와 0~1 값으로 보고하며 줄어들지 않습니다. 실패해도 마지막 보고는 (Ready, 1) 이라 로딩 화면이 닫히고, 성공 여부는 반환값과 `IsReady` 로 확인합니다.
- 언어 전환은 한 번에 하나씩, 마지막 요청을 우선합니다. 새 언어 데이터를 모두 만든 뒤 참조 하나만 바꿔, 전환 도중의 조회는 이전 언어의 완전한 데이터를 봅니다.
- `ILanguagePreparer` 로 폰트 같은 언어별 리소스를 전환 전에 준비하고, 준비에 실패하면 전환을 취소해 지금 언어를 유지합니다.

**UI 컴포넌트** (`CocoaLib.Localization.UI`, uGUI 2.0 이상)

- `AutoLocalizedText`: 인스펙터에서 고른 `LocalizedString` 을 TMP 글자에 채우고 언어가 바뀌면 다시 채웁니다. 서식 인자는 `SetArguments`, 항목과 인자를 함께 바꿀 때는 `SetEntry` 를 씁니다.
- `AutoLocalizedDropdown`: 고정된 선택지 목록을 현지화하고 선택 번호를 유지합니다.
- `LanguageDropdown`: 사용 가능한 언어를 그 언어 이름으로 보여 주고 고르면 바로 전환합니다.
- 컴포넌트는 정적 이벤트 대신 내부 목록에 O(1) 로 등록·해제되어, 목록 칸이 많이 켜지고 꺼져도 가비지가 없습니다.

**언어별 폰트**

언어마다 다른 TMP 폰트(`FontGroup`: 폰트와 Outline 같은 이름 붙은 스타일 머티리얼)를 `LocalizedFontSettings` 에 적고, 글자에 `AutoLocalizedFont` 를 붙입니다. 지금 언어의 그룹 하나만 메모리에 두고, 새 폰트는 전환 준비 단계에서 읽어 글자와 같은 프레임에 적용하며, 이전 폰트는 꺼진 글자의 내부 캐시까지 비운 뒤 놓습니다. 프리팹의 TMP 글자는 작은 기본 폰트를 참조하게 두어야 한중일 폰트가 메모리에 붙잡히지 않습니다. 정확한 해제에는 `AddressablesFontGroupLoader` 를 권합니다.

**마스터 테이블 → String Table 동기화** (`CocoaLib.Localization.Editor`)

Table Generator 설정의 Localization Sheets 에 시트와 컬렉션 이름을 등록하면, 생성 코드에 `[LocalizationTable]` 이 붙고 테이블 에셋이 임포트될 때마다 키와 언어 열 값이 String Table Collection 에 반영됩니다. 손으로 만든 테이블에는 특성을 직접 붙이면 됩니다.

- 기존 키는 ID 를 유지한 채 값만 바꿔, 이미 연결된 `LocalizedString` 참조가 끊기지 않습니다.
- 언어 열은 이름이 프로젝트 Locale 코드와 같은 문자열 필드(`ko`, `en`, `zh_Hans` …)입니다. 메모 같은 다른 문자열 열이 있으면 설정의 `LocaleColumns` 에 언어 열만 적으세요.
- 데이터를 읽지 못했거나, 빈 키·중복 키가 있거나, 시트를 바꾼 뒤 아직 컴파일 전이라 enum 이 옛것이면(키 이름 지문으로 확인) 그 컬렉션을 바꾸지 않습니다.
- 시트에서 사라진 키는 지우되(`RemoveMissingKeys`), 지울 수가 많으면 자동 동기화는 삭제를 멈추고 메뉴 실행은 확인을 받습니다.
- 메뉴: `Cocoa > Lib > Localization > 테이블 → String Table 동기화 (전체)`, 테이블 인스펙터와 Assets 메뉴의 `String Table 동기화`.

### Patch (원격 패치)

정적 서버(CDN)에 올린 서명된 매니페스트 하나로 원격 설정, 킬 스위치, 마스터 테이블, Addressables 카탈로그, 코드 핫픽스를 내려보냅니다. 외부 패키지 없이 동작하며, UniTask 가 있으면 `UniTask`, 없으면 `Task` 를 반환합니다.

```csharp
var client = new PatchClient(new PatchClientOptions { BaseUrl = "https://cdn.example.com/patch/live/", Channel = "live" });
client.AddHandler(new RemoteConfigPatchHandler());          //== kind=config
client.AddHandler(tableHandler);                            //== kind=table (MasterTablePatchHandler)
client.AddHandler(new HotfixPatchHandler());                //== kind=code (CocoaLib.Hotfix)

PatchPlan plan = await client.CheckAsync();                  //== 서명·만료·sequence 검증, 킬 스위치·인라인 설정은 여기서 바로 반영
if (plan.HasUpdates)
{
    PatchApplyResult result = await client.ApplyAsync(plan);  //== 종류별로 받기 → 해시 확인 → 검증 → 적용, 실패하면 그 종류만 되돌림
}

float rate = RemoteConfig.GetFloat("gold_rate", 1f);
if (PatchKillSwitch.IsFeatureEnabled("event")) { /* … */ }
```

**서버 구조와 매니페스트**

```
live/
  patch-manifest.json         //== 매니페스트(JsonUtility 형식)
  patch-manifest.json.sig     //== 매니페스트 바이트 전체의 RSA 서명(원시 바이트)
  config/12/main              //== 항목 파일: {kind}/{sequence}/{id}
  code/12/CocoaHotfixPatch.dll
```

```json
{
  "schema": 1, "channel": "live", "appId": "com.company.game", "sequence": 12,
  "issuedAt": "2026-12-22T00:00:00Z", "expiresAt": "2026-12-29T00:00:00Z",
  "appVersion": "", "buildId": "", "keyId": "live-2027",
  "killSwitch": { "disableCodeHotfix": false, "disableDataPatch": false, "disabledFeatures": ["event"] },
  "config": [ { "key": "event_name", "value": "겨울 축제" } ],
  "entries": [ { "kind": "config", "id": "main", "url": "config/12/main", "sha256": "…", "size": 120, "buildId": "", "minAppVersion": "" } ]
}
```

- 검증 순서: 서명 → 스키마·채널·appId → 만료 → sequence(채널마다 마지막으로 받아들인 값보다 작으면 거부, 같으면 그 채널에서 마지막으로 받아들인 매니페스트의 SHA-256 — 채널별로 state.json 에 기록 — 과 같을 때만 허용. 같은 번호로 다른 내용이 서명돼도 둘 사이를 오가며 되돌아가지 않고, 채널을 바꿨다 돌아와도 같은 서버 매니페스트는 받음. 해시 기록이 없는 이전 형식의 state 면 같은 번호를 받음) → appVersion·buildId → 항목 형식(안전한 id, sha256, code 항목의 buildId, 같은 (kind, id) 중복 거부) → 파일마다 크기·SHA-256. 서명이 맞기 전에는 keyId 말고는 해석하지 않습니다. 실패는 `PatchStatus`(BadSignature, AppIdMismatch, Expired, OldSequence, HashMismatch …)로 돌려줍니다.
- 앱 식별자: 매니페스트의 `appId` 는 필수이고 클라이언트의 `PatchClientOptions.AppId`(기본 `PatchBootOptions.PlatformDefaultAppId` — `Application.identifier` 이고, 그 값이 비는 Windows·Linux 플레이어에서는 "회사 이름.제품 이름")와 같아야 합니다. 에디터에서도 활성 빌드 대상이 Windows·Linux 면 플레이어와 같은 값을 쓰며, 게시 도구의 개발용 기본 appId 와 패치 빌더가 새로 만드는 명세도 이 값입니다. 같은 서명 키·채널을 쓰는 다른 게임의 매니페스트를 끼워 넣지 못하게 합니다. 그래도 서명 키는 앱마다 따로 두는 것을 권장합니다. Android·iOS 처럼 플랫폼마다 식별자가 다르면 공용 AppId 를 정해 `PatchClientOptions.AppId` 와 `PatchBootOptions.AppId`(부팅 재검증 — `[RuntimeInitializeOnLoadMethod(AfterAssembliesLoaded)]` 에서 설정)에 같은 값을 넣거나, 플랫폼별 채널로 따로 게시하세요. 쓰는 AppId 가 비어 있으면 한 번 경고합니다. 기본값(`Application.identifier`·`version`)은 메인 스레드에서 처음 읽은 값을 저장해 씁니다(SubsystemRegistration 에서 비운 뒤 미리 읽음 — 도메인 리로드 없는 Play 에서도 새 값).
- 서명: RSA 3072 비트, PKCS#1 v1.5, SHA-256(`RsaSignatureVerifier`, `RSA.Create() ?? new RSACryptoServiceProvider()`). 클라이언트에는 공개키만 들어가고, 대칭 HMAC 은 서명에 쓰지 않습니다(앱에서 키를 꺼내면 누구나 서명할 수 있기 때문). 공개키는 keyId 별로 여러 개를 두며(`PatchTrustStore` 에셋을 `Resources/CocoaPatchTrustStore` 에 두거나 `PatchKeyRing.Default.RegisterRsa`), 원격으로 키를 바꾸는 기능은 일부러 없습니다.
- `dev-` 로 시작하는 개발용 키의 서명은 에디터와 Development Build 에서만 받아들이고, 릴리스 빌드는 거부합니다. 서명 확인 끄기(`SkipSignatureInEditor`)는 `UNITY_EDITOR` 에서만 존재합니다.
- 캐시 슬롯: `persistentDataPath/cocoalib-patch/{kind}/` 아래 staging → active → previous. 항목 파일은 `{kind}/blobs/{sha256}` 에 한 번만 두고, 슬롯 폴더에는 `slot.json` 과 `manifest.pack`(매니페스트 원본과 서명을 한 파일로 묶어 한 번에 바꿈 — 중간에 꺼져도 짝이 어긋나지 않음)만 둡니다. 바뀐 파일만 받아 검증이 끝나면 폴더 이름만 바꿔 올리며(바뀌지 않은 파일은 복사하지 않되, 다시 올릴 때 blob 의 크기·해시를 다시 확인하고 틀리면 지워 다음에 다시 받음 — 읽기 자체가 실패하면 지우지 않고 `DownloadFailed` 로 두되 다음 확인에서 그 항목을 다시 받음), 실패하면 previous 로 되돌립니다. 두 이름 바꾸기 사이에서 앱이 꺼져도 다음에 마저 올리거나 되돌리고, 어느 슬롯도 가리키지 않는 blob 은 지웁니다.
- 크기 상한: 매니페스트 256KB, 서명 4KB(최대값이기도 함 — 캐시의 매니페스트·서명 묶음 파일과 같은 `PatchFiles.MaxSignatureBytes`), 항목 64MB(`PatchClientOptions.Max*Bytes`)와 handler 별 상한(설정 1MB, 테이블 16MB, 카탈로그 32MB, 코드 DLL·PDB). 항목은 매니페스트의 size 를 상한으로 받고 Content-Length 를 먼저 보며, 넘으면 받기 전에 `PatchStatus.TooLarge` 로 거부합니다. 256KB 가 넘는 파일의 해시는 스레드 풀에서 계산합니다(WebGL 은 스레드가 없어 그 자리에서). 크기가 다른 blob 은 다시 받고, 부팅 검증에서 해시가 맞지 않은 blob 은 지워 다음 확인에서 다시 받습니다.
- 부팅 재검증(`PatchBootOptions`: Channel, Keys, ExpiryGraceDays, CacheRoot, AppId, AppVersion — 클라이언트 옵션과 같은 값으로): 앱을 켤 때 디스크의 슬롯(설정·테이블·카탈로그·코드)은 함께 남긴 매니페스트 원본과 서명을 다시 확인하고 그 매니페스트의 해시로 파일을 대조한 뒤에만 씁니다. 채널, appId, appVersion(값이 있으면 지금 앱 버전과 같아야 함 — 앱을 업데이트하면 옛 버전용 슬롯·인라인 설정을 올리지 않음), buildId, 만료(+ 유예 30 일 — 오프라인으로 며칠 켜도 받은 수정이 바로 사라지지 않게), sequence(그 종류의 슬롯 하한 — 마지막으로 올렸거나 다시 찍은 sequence — 보다 옛 슬롯은 거부)를 확인 때와 같은 비교로 보고, 항목마다 최소 앱 버전·buildId 규칙을 다시 적용해 지금 앱에 맞지 않는 항목은 올리지 않습니다. 하한은 Commit·Restamp 때만 올라가므로, 새 매니페스트를 확인만 하고 적용하지 못한 채 꺼지거나 다운로드가 실패해도 기존 슬롯이 그대로 쓰입니다. 재전송 방지용 "받아들인 sequence" 와는 따로 둡니다. 에디터와 데스크톱 플레이어는 회사·제품 이름이 같으면 `persistentDataPath` 가 같아 캐시와 받아들인 sequence 를 함께 쓰므로, 에디터에서 더 높은 sequence 를 받은 뒤 빌드에서 낮은 매니페스트를 받으면 `OldSequence` 가 됩니다(다시 게시해 sequence 를 올리면 됨). 옛 슬롯 되돌리기 방지는 원격 공격(옛 매니페스트 재전송) 기준이며, 기기의 state.json·슬롯 파일을 직접 고치는 로컬 변조는 범위 밖입니다. 확인할 때마다 바뀌지 않은 슬롯의 매니페스트도 최신으로 바꿔 두므로 정상적으로 확인하는 앱은 만료에 걸리지 않습니다.
- 킬 스위치(`PatchKillSwitch`): "로컬에서 켜짐 AND 원격에서 끄지 않음" 으로 판단해 원격에서는 끄기만 할 수 있습니다. 부팅 때는 부팅 채널(`PatchBootOptions.Channel`)의 값만 씁니다: state.json 의 채널별 값과, 서명을 다시 확인한 그 채널의 마지막 매니페스트(`latest-{채널}.pack` — 매니페스트·서명 묶음)의 값을 합쳐(끄기 우선) 오프라인으로 켜도 걸리며, 서명 없는 state 값으로는 켤 수 없습니다. 주입 대상이 아닌 어셈블리(CocoaLib.Patch)에서 판단합니다. 원격에서 끈 기능은 끄기를 뺀 새 매니페스트를 앱이 받아야 다시 켜지므로, 오프라인 기기에서는 다음 확인 전까지 꺼진 채로 남습니다.
- 원격 설정(`RemoteConfig`): config 파일 층 → 매니페스트 인라인 → `SetDefault` 내장 기본값 순서로 찾습니다. 별도의 서명 없는 파일에 남기지 않고, 부팅 때 서명을 다시 확인한 마지막 매니페스트의 인라인 값과 해시가 맞는 config 슬롯 파일에서 다시 만듭니다(데이터 킬 스위치가 꺼져 있으면 파일 층은 생략). 조회는 층이 바뀔 때만 만드는 불변 스냅숏을 읽어 잠금·할당이 없습니다. 숫자는 InvariantCulture 로 읽습니다. 디스크에서 다시 만들지 못하면(메인 스레드가 아닌 곳에서 처음 조회, 공개키 Trust Store 를 아직 읽지 못함 등) 그 조회는 기본값으로 답하고 다음 조회에서 다시 시도합니다.
- 항목 id 와 kind 는 영문·숫자·`-_.` 만, sha256 은 16 진수 64 자만 쓰며, 캐시가 쓰는 이름(`slot.json`, `manifest.pack`, `staging`, `active`, `previous`, `blobs`, `state.json`, `latest.pack`, `latest-` 로 시작하는 이름, `*.tmp`)과 같은 (kind, id) 중복은 거부합니다. code 항목은 buildId 가 필수입니다. 먼저 받아 둔 계획(`PatchPlan`)이 그사이 받아들인 sequence 보다 옛것이면 Apply 가 `OldSequence` 로 거부하고, 코드 항목의 철회(매니페스트에서 빠지거나 코드 킬 스위치로 꺼짐)는 킬 스위치와 상관없이 처리합니다. 같은 캐시 루트를 쓰는 `PatchClient` 가 여럿이면 루트 단위로 잠가 한 번에 하나의 Check·Apply 만 돌고, 겹치면 기다리지 않고 `Canceled` 를 돌려줍니다. 잠근 직후 state·슬롯 기록을 디스크에서 다시 읽어 다른 클라이언트가 그사이 올린 값을 덮어쓰지 않습니다.
- 전송: `IPatchTransport` 는 바이트를 받는 계약입니다(`UnityWebRequestPatchTransport`, 테스트·샘플용 `FolderPatchTransport`). Network 모듈의 `ITransport` 는 본문을 문자열로 다루고 UniTask 가 필요해 DLL 같은 바이너리 전송과 분리했습니다. `PatchClientOptions.StallTimeoutSeconds`(기본 30)는 요청 전체 시간이 아니라 받은 바이트가 그 시간 동안 늘지 않으면 멈추는 정체 시간이라, 느린 회선에서도 큰 파일이 진행되는 동안은 끝까지 받습니다(앱이 백그라운드·일시정지로 멈춰 있던 시간은 세지 않음). https 가 아닌 주소는 한 번 경고합니다. http 는 Player Settings > Other Settings > `Allow downloads over HTTP` 가 `Not allowed`(Unity 2022 이후 기본)면 요청이 시작되지 않으며, 이때 전송은 예외 대신 실패 결과(설정 안내 포함)를 돌려주고 PatchClient 는 그 종류의 staging 을 버리고 `DownloadFailed` 로 끝냅니다. 출시 빌드는 https 를 쓰세요.
- 게시: `PatchSigner`(에디터 어셈블리, UnityEditor API 를 쓰지 않아 batchmode CLI·메뉴·테스트가 같은 코드)가 키 만들기, 매니페스트 직렬화·서명, 폴더 게시를 합니다. 파일을 먼저 쓰고 매니페스트를 마지막에 써서 매니페스트만 보이고 파일이 없는 순간이 생기지 않습니다. 개인키는 프로젝트 밖(`~/.cocoalib/keys`, macOS·Linux 에서는 권한 600 으로 씀)에 둡니다. CI 의 환경변수 키(`COCOALIB_PATCH_KEY`)는 `COCOALIB_PATCH_KEY_ID` 가 요청한 keyId 와 정확히 같을 때만 쓰고, `dev-` 키 요청에는 쓰지 않습니다. 매니페스트는 `appId` 가 필수이고, 만료까지 90 일을 넘으면 경고, 365 일을 넘으면 서명하지 않습니다. 게시 명세(`publish.json`)의 sequence 가 0 이면 출력 폴더의 기존 게시본 + 1 이고, 기존 게시본이 없는 폴더(새 폴더·다른 PC)면 sequence 를 직접 적어야 하며, 게시본보다 크지 않은 sequence 는 거부합니다(같은 번호로 다른 내용을 서명하면 클라이언트가 거부). 매니페스트는 채널 전체의 스냅숏이므로 명세에는 그 채널에 계속 둘 항목·설정·킬 스위치를 모두 적습니다(빠진 것은 철회됨).
- 서명 도구: 에디터 메뉴 `Cocoa > Lib > Hotfix > 서명 키` 는 개발용(dev-) 키만 만들고 그 키로만 게시합니다(`게시 명세로 폴더에 게시 (dev 키)`, 명세는 `publish.json`). 출시용 키는 batchmode CLI 로만 씁니다. code 항목(.dll)은 서명 직전에 다시 검사해(패치 빌더가 만든 진입 타입, 금지 호출) 통과해야 서명하며, Mono.Cecil 이 없으면 code 항목 서명을 거부합니다.
- `PatchKeyGuard`: 핫픽스 주입을 켰거나 프로젝트에 `PatchTrustStore` 에셋이 있을 때만, 빌드 전에 Assets, Packages(임베디드 패키지), manifest.json 의 `file:` 로컬 패키지(CocoaLib 자신과 설정 `개인키 검사 제외 경로` 는 제외)에서 개인키로 보이는 파일(`*.private.xml`, RSA XML — `.cs` 의 문자열 상수 포함, PEM 머리글, 머리글 없는 PKCS#8·PKCS#1 Base64, 바이너리 DER 개인키 PKCS#1·PKCS#8·PKCS#12 — `.der` `.key` `.p8` `.p12` `.pfx` 와 그 밖의 파일)을 찾으면 빌드를 멈춥니다. 글자 파일(`.cs` `.json` `.asset` `.unity` `.prefab` `.md` `.csv` 등 — `.cs` 도 같은 규칙)은 4MB 까지 전체를 바이트 그대로 ASCII 로 보고(UTF-16 BOM 파일은 글자로 풀어서) (경로·크기·수정 시각) 캐시를 써 다시 읽지 않으며, 그 밖의 파일은 앞 몇 바이트로 DER 머리만 봅니다. `.meta` 는 건너뛰고, 폴더·파일을 읽지 못하면 그 경로만 건너뜁니다. 일부러 둔 파일(서드파티 테스트 인증서, Android 서명용 `.keystore` 등)은 `Project Settings > Cocoa Lib > Hotfix` 의 `개인키 검사 제외 경로` 에 적으세요(Windows·macOS 는 대소문자를 가리지 않고 비교).

```
Unity -batchmode -quit -projectPath . -executeMethod Cocoa.Lib.Editor.Hotfix.PatchSignerCli.GenerateKey -keyId live-2027
Unity -batchmode -quit -projectPath . -executeMethod Cocoa.Lib.Editor.Hotfix.PatchSignerCli.Publish -spec patch/publish.json -out build/cdn/live -keyId live-2027
```

**항목 종류(handler)**

| kind | handler | 효과 시점 | 내용 |
|---|---|---|---|
| `config` | `RemoteConfigPatchHandler` | 바로 | `{"items":[{"key","value"}]}` 를 RemoteConfig 의 파일 층으로 |
| `table` | `MasterTablePatchHandler` | 바로 | `JsonUtility.ToJson(테이블 에셋)` 결과. 기존 에셋은 고치지 않고 같은 타입의 새 인스턴스를 만들어 등록한 콜백으로 넘김(빈 테이블은 거부, 항목이 빠지면 내장 테이블로, 등록하지 않은 id 는 받지 않고 이미 받아 둔 것은 그대로 둠) |
| `catalog` | `AddressablesCatalogPatchHandler` | 바로 | Addressables 콘텐츠 카탈로그(`.json`/`.bin`). 새 카탈로그가 성공한 뒤 이전 것을 뺌(`CocoaLib.Patch.Addressables`). 새 주소를 더하는 용도이며, 기존 카탈로그의 같은 주소를 덮어쓰지는 않습니다(기존 locator 순서를 바꾸지 않음) |
| `code` | `HotfixPatchHandler` | 다음 실행 | 코드 핫픽스 DLL(아래 Hotfix) |

- handler 는 종류마다 독립이라 한 종류가 실패해도 다른 종류는 적용됩니다. 앱을 다시 켰을 때 테이블은 `MasterTablePatchHandler.ApplyActive`, 카탈로그는 Addressables 초기화 뒤 `LoadActiveAsync` 로 지난번 패치를 다시 올립니다(둘 다 부팅 재검증을 거침). 원격 설정은 자동입니다. 교체된 테이블 인스턴스는 내장 에셋을 빼고 Destroy 합니다.
- 직접 만든 종류는 `IPatchHandler`(CheckEntry 로 받기 전 거르기 → Stage 검증 → CommitAsync 적용 → Revert)를 구현해 등록합니다. Stage 에서는 `PatchStageContext.ReadEntry` 로 방금 받은 바이트를 다시 읽지 않고 씁니다. 같은 종류의 다른 항목에 딸린 항목(예: 패치 DLL 이 없으면 쓸모없는 보조 파일)은 선택 계약 `IPatchEntryDependency.IsNeeded(entry, accepted)` 도 구현합니다. `PatchClient` 가 그 종류의 CheckEntry 를 마친 뒤 받아들인 항목 목록과 함께 묻고, false 면 그 항목을 받지 않고(`PatchStatus.Disabled`) 슬롯 기록에서도 뺍니다.
- 샘플: Package Manager 의 CocoaLib > Samples > `Patch (원격 설정·킬 스위치)`.

### Hotfix (코드 핫픽스, 선택)

> **정책 경고.** iOS App Store 심사 지침과 Google Play 정책은 앱의 기능을 바꾸는 코드 다운로드를 제한합니다. 핫픽스는 버그 수정에만 쓰세요. 스토어 정책을 지킬 책임은 앱 개발자에게 있습니다. 서명 키가 유출되면 앱 동작이 원격으로 바뀔 수 있으니 출시용 키는 오프라인 PC 나 CI 비밀 값으로만 다루세요.

출시한 빌드의 버그를 서명된 C# 패치 DLL 로 고칩니다. 빌드 때 대상 함수 시작에 "패치가 있으면 패치를 부르고 끝" 분기를 넣고(Mono.Cecil IL 주입), 부팅 때 받아 둔 패치를 검증해 그 분기에 연결합니다. 실행기는 Mono(에디터, Mono 백엔드 빌드), 또는 IL2CPP + HybridCLR(선택 패키지, 아래 "IL2CPP (HybridCLR)")입니다. HybridCLR 가 없는 IL2CPP 빌드는 원본 코드로 동작합니다(데이터 패치는 그대로).

**설치**

1. `Cocoa > Lib > Hotfix > Mono.Cecil 설치` — `com.unity.nuget.mono-cecil`(1.11.4 이상, 메뉴는 1.11.4 를 설치)은 CocoaLib 의 필수 의존성이 아니라 핫픽스를 쓰는 프로젝트만 설치합니다. 설치되면 정의 기호 `COCOALIB_CECIL` 로 주입기·패치 빌더(`CocoaLib.Hotfix.Editor.Cecil`)가 컴파일됩니다.
2. `Project Settings > Cocoa Lib > Hotfix` 에서 `핫픽스 주입 사용` 을 켭니다(기본 꺼짐).
3. 공개키를 `Resources/CocoaPatchTrustStore` 에 넣습니다. 부팅 때 패치를 올리기 전에 저장된 매니페스트 서명을 다시 확인합니다.
4. IL2CPP 로 출시하면 HybridCLR 를 설치합니다(아래 "IL2CPP (HybridCLR)").

**바꿀 수 있게 할 함수 표시**

```csharp
public sealed class Hero
{
    private int _hp = 100;

    [Hotfixable]                       //== 메서드, 프로퍼티, 클래스·구조체에 붙임
    public void TakeHit(int damage) { _hp = BattleMath.ApplyDamage(_hp, damage); }

    [NoHotfix]                         //== 결제·광고·인증·저장 암호화처럼 바뀌면 안 되는 코드
    public void Save() { … }
}
```

- 기본은 `[Hotfixable]` 이 붙은 함수만 주입합니다. 설정의 `모든 함수 자동 주입` 을 켜면 `[assembly: Hotfixable]` 어셈블리의 모든 함수(`[NoHotfix]`·자동 제외 빼고)가 대상입니다. 켤 때 경고 다이얼로그(시스템 언어가 한국어면 한국어, 아니면 영어)에서 `켜기` 를 눌러야 켜지고, 켜진 동안 빌드마다 주입한 함수 수를 콘솔 경고로 남깁니다.
- 하드 거부(속성으로도 못 켬): CocoaLib 의 Security 네임스페이스와 Ads 어셈블리, Patch·Hotfix 기반 코드(킬 스위치가 패치로 바뀌면 안 됨), Unity·System 어셈블리, 결제·인증으로 보이는 이름(설정 목록: Purchase, Payment, Billing, Receipt, Authenticat, Authoriz, Login, SignIn, Credential, Password). Save·Network 는 기본 제외이며 설정으로 켭니다. 이름 패턴은 부분 일치라 메서드뿐 아니라 타입·필드 이름에도 걸립니다(주입·통로는 네임스페이스를 포함한 타입 전체 이름, 패치 검사는 타입·멤버 이름만). `Login` 처럼 넓은 패턴은 `LoginRewardView` 같은 게임 코드도 막으므로 프로젝트에 맞게 목록을 조정하세요.
- 자동 제외(Injection Report 에 이유): 생성자·정적 생성자, 제네릭 메서드와 제네릭 타입의 멤버, 컴파일러 생성 타입·메서드(람다, 상태 기계 — `[CompilerGenerated]` 또는 '<' 로 시작하는 이름. 제네릭 인터페이스의 명시적 구현 `IComparer<int>.Compare` 는 주입 대상, 프로퍼티 접근자도 허용), abstract·extern·인터페이스, `[BurstCompile]`, 포인터·fixed·stackalloc, 가변 인자, ref 반환(수식자가 붙은 virtual `ref readonly` 포함). async 와 IEnumerator 메서드는 시작 메서드만 통째로 바뀝니다. `[Hotfixable]` 을 직접 붙였는데 주입하지 못한 메서드는 빌드 콘솔 경고와 보고서에 남깁니다.
- 자동 주입에서만 더 빼는 것: 자동 프로퍼티 접근자와 IL 이 설정 `자동 주입 제외 크기(IL 바이트)`(기본 16, 0 이면 크기로는 빼지 않음) 이하인 단순 메서드(패치할 일이 드물고 분기가 본문보다 커짐).
- Burst: `[BurstCompile]` 타입·메서드가 부르는 같은 어셈블리의 메서드(호출을 따라 전이적으로, 그리고 도달한 본문이 제네릭 인자·생성·지역 변수로 쓰는 같은 어셈블리 구조체에서 Burst 가 제네릭으로 닿을 수 있는 인터페이스 구현·`Equals`·`GetHashCode`·`CompareTo`·연산자 — `Sort(arr, new MyComparer())` 의 명시적 인터페이스 구현 포함. 관리 클래스를 받는 메서드나 `ToString` 은 실제로 부를 때만)는 Burst 가 함께 컴파일하는데 주입한 분기는 Burst 가 컴파일할 수 없어 빌드가 실패합니다. 그래서 자동 주입과 타입에 붙인 `[Hotfixable]` 에서는 빼고 경고하며, 메서드에 직접 붙인 `[Hotfixable]` 은 그대로 주입하되 경고하므로 Burst 잡이 부르는 메서드에는 붙이지 마세요. 다른 어셈블리의 헬퍼를 거쳐 다시 이 어셈블리를 부르는 경로는 따라가지 않습니다(범위 밖).

**주입 결과**

```
ldsfld    __HotfixSlots::S_3     // 패치 델리게이트, 없으면 null
dup
brfalse.s POP                    // 패치가 없을 때 비용: 정적 필드 읽기 + dup + 분기 + pop, 할당 없음
ldarg.0 … ldarg.n                // 인스턴스는 this 가 첫 인자(구조체는 ref this)
callvirt  Invoke
ret
POP: pop
(원래 본문)
```

인자 두 개짜리 정적 메서드면 17 바이트가 늘어납니다. 넣은 뒤 본문 전체를 짧은 형식(ldarg.s, brfalse.s …)으로 맞춥니다.

- 슬롯은 어셈블리마다 `__HotfixSlots`(internal, 정적 생성자 없음)의 정적 델리게이트 필드입니다. 인자 16 개 이하이고 ref/out/in·ref struct 가 없으면 `Func`/`Action` 을 다시 쓰고, 그 밖(인자 17 개 이상, 구조체 ref this, ref/out/in, Span)은 시그니처별 델리게이트 `Sig_N` 을 만듭니다.
- 주입한 타입마다 안쪽에 `__HotfixAccess`(internal) 접근 통로가 생겨 private·protected 멤버를 패치에 엽니다. private 은 같은 어셈블리라도 선언 타입 밖에서 접근할 수 없어 타입마다 둡니다. 대상 어셈블리에는 `[InternalsVisibleTo("CocoaHotfixPatch")]` 가 들어가 internal 은 패치가 직접 씁니다.
  - 범위(설정 `private 접근 통로 범위`): `Auto`(기본 — 필드는 주입한 타입마다, 메서드·생성자는 타입에 `[Hotfixable]` 을 붙인 경우만), `None`, `Fields`, `FieldsAndMethods`. 통로는 빌드 크기를 늘리고 출시 뒤 private 상태를 바꾸는 길이 되므로 필요한 만큼만 엽니다.
  - 필드는 ref 를 돌려주고(`F_`), readonly 필드는 값을 돌려주는 getter 만 둡니다(`R_`, 패치에서 읽기만 가능). 메서드(`M_`)·생성자(`N_`)는 호출을 전달합니다. 참조 타입의 인스턴스 메서드 통로는 비가상이어도 `callvirt` 로 불러 패치의 `self.Foo()` 처럼 null 이면 NullReferenceException 이 납니다. 모든 통로는 `AggressiveInlining` 입니다.
  - `[NoHotfix]` 를 붙인 필드·메서드·타입, 금지 이름(결제·인증), 하드 거부 네임스페이스의 멤버는 범위와 상관없이 통로를 만들지 않습니다. private 중첩 열거형·델리게이트에는 통로 클래스를 만들지 않습니다.
  - 원본 복사본(설정 `원본 복사본(__orig) 생성`, 기본 끔)을 켜면 `Foo__orig` 마다 통로(`M_`)가 범위와 상관없이 생겨, 패치에서 `self.Foo__orig(...)` 로 원래 동작을 부를 수 있습니다(재작성기가 통로 호출로 바꿈).
- 빌드 ID: 어셈블리마다 SHA-256(이름, 주입 후 내용 해시, 플레이어 지문) 앞 32 자를 `__HotfixSlots.BuildId` 상수와 `GetBuildId()` 로 넣습니다. 플레이어 지문은 Unity 버전·스크립팅 백엔드·플랫폼·Development 여부와 이 빌드의 모든 플레이어 스크립트 DLL·미리 컴파일된 관리 DLL(Assets/Plugins 등)의 이름:MVID 를 합친 값이라, 주입하지 않은 어셈블리만 바뀐 빌드도 다른 ID 를 받습니다. 앱의 코드 빌드 ID(`PatchBuildInfo.CodeBuildId`, 매니페스트 code 항목의 buildId)는 어셈블리 ID 를 정렬해 `+` 로 이은 값이고, 패치의 Apply 는 어셈블리마다 따로 대조합니다.
- Bee 증분 빌드가 이미 주입된 DLL 을 다시 넘기면 다시 주입하지 않고, DLL 안에 넣어 둔 기록(map 리소스)의 내용 해시·지문·ID 가 이번 빌드와 같은지 확인합니다. 다르면 주입 전에 Library/CocoaHotfix/pristine 에 보관해 둔 원본으로 되돌려 이번 지문으로 다시 주입하고, 원본이 없을 때만 빌드를 멈추고(`BuildFailedException`) Clean Build 를 안내합니다. DLL 은 하나씩 읽기 → 주입 → 쓰기 → 닫기 순서로 다뤄 메모리를 아낍니다. 원본으로 되돌릴 때 보관한 DLL 과 PDB 의 시각을 함께 갱신해 30 일 정리가 쓰는 짝을 나눠 지우지 않습니다.
- 기준 빌드 보관: `HotfixBuilds/{폴더}/` 에 `hotfix-map.json`(슬롯 ↔ 시그니처 ↔ 원래 IL 해시, 지문, Development 여부), `injection-report.txt`, `assemblies.json` 을 남깁니다. DLL(과 설정에 따라 PDB)은 주입한 어셈블리와 그것이 참조하는 스크립트 어셈블리만 `HotfixBuilds/store/{sha256}` 에 한 번씩 두어 빌드끼리 나눠 씁니다. 폴더 이름은 빌드 ID(어셈블리가 여럿이면 결합 ID 의 해시)입니다. 출시한 빌드의 폴더와 `store/` 는 버전 관리에 넣어 두세요.
- 빌드 훅은 `IPostBuildPlayerScriptDLLs` 이며, 실제 플레이어 빌드(`report.summary.outputPath` 가 있음)에서만 돕니다. 보고서에 DLL 목록이 없으면 이번 플레이어 빌드의 어셈블리 이름 집합(`CompilationPipeline.GetAssemblies`)에 든 DLL 만 골라 쓰는데, Unity 가 스크립트 DLL 을 복사해 두고 실제로 플레이어에 넣는 `Temp/StagingArea/Data/Managed` 를 먼저 보고 없을 때만 Library/Bee/PlayerScriptAssemblies 를 봅니다(Bee 폴더에만 주입하면 플레이어에는 주입 전 DLL 이 들어감). PDB 를 함께 다시 씁니다. 주입·보관 중 예외는 모두 `BuildFailedException` 으로 바꿔 빌드를 멈춥니다(반쯤 주입된 DLL 로 출시하지 않게).
- 링커 보존(설정 `링커 보존 범위`, `IUnityLinkerProcessor`): 생성물(통로, 원본 사본, `GetBuildId`)에는 `[Preserve]` 가 붙고, link.xml 은 `GeneratedOnly`(기본 — 슬롯·표식·통로 클래스), `OwnerTypes`(주입한 타입 전체), `All`(어셈블리 전체) 중 하나로 씁니다. 범위가 좁으면 게임 코드가 부르지 않던 public 메서드를 패치가 부를 때 링커가 지운 뒤일 수 있습니다.

**빌드 크기 측정**

보고서(`injection-report.txt`)는 늘어난 IL 바이트와 생성물 수(Func/Action 닫힌 제네릭 수와 그중 값 타입 인자가 있는 수, `Sig_N`, 통로·전달 메서드, 추가 타입, `[Preserve]` 수)를 적습니다. IL 은 Mono 빌드 크기의 하한일 뿐입니다. IL2CPP 는 메서드마다 C++ 함수를 만들고 값 타입 인자 제네릭은 인스턴스화마다 코드가 따로 생기므로, 크기는 직접 재야 합니다.

1. 같은 커밋으로 주입을 끈 빌드와 켠 빌드(HybridCLR 없는 IL2CPP 는 설정 `HybridCLR 없이 IL2CPP 주입(측정용)`)를 만듭니다.
2. 두 빌드의 Build Report(Editor.log 의 Build Report 또는 Build Profiles 창)에서 스크립트·IL2CPP 데이터 크기와 실행 파일 크기를 비교합니다. Android 는 APK/AAB 안의 `libil2cpp.so`, iOS 는 Xcode 의 링크 맵을 봅니다.
3. 늘어난 크기가 크면 자동 주입을 끄거나(명시 `[Hotfixable]` 만), 통로 범위를 `Fields`/`None` 으로, 링커 보존을 `GeneratedOnly` 로 줄입니다. IL2CPP 의 `IL2CPP Code Generation = Faster (smaller) builds` 는 제네릭 코드를 나눠 써 값 타입 Func/Action 증가분을 줄여 줍니다(대신 실행이 약간 느려질 수 있음).

**부팅 적용과 롤백**

- `RuntimeInitializeOnLoadMethod(BeforeSceneLoad)` 에서 메인 스레드로 한 번: 빌드 ID 확인 → 킬 스위치·자동 적용 확인 → code 슬롯의 저장된 매니페스트 서명 재확인과 DLL SHA-256 대조 → (IL2CPP + HybridCLR 면 AOT 메타데이터 보충) → `Assembly.Load(dll, pdb)`(HybridCLR 는 PDB 없이) → `CocoaHotfixPatchEntry.Apply()`. 올린 어셈블리는 내릴 수 없어(Mono, HybridCLR 모두) 새 패치는 다음 실행부터 효과가 납니다(`PatchApplyResult.RequiresRestart`).
- 올릴 DLL 은 code 슬롯 기록(확인 때 걸러져 실제로 받아 둔 항목)에 있으면서 서명된 매니페스트에도 있는(앱 버전·빌드 ID 규칙을 다시 통과한) 것만입니다. 확인 때 꺼짐·다른 앱 버전·크기 초과로 걸러진 DLL 은 서명된 매니페스트에 있어도 올리지 않고, DLL 이 걸러져 PDB 만 남은 슬롯은 "패치 없음"(이전 DLL 철회)으로 받아들입니다. `Apply()` 가 슬롯 몇 개를 대입한 뒤 예외로 끝나면 모든 슬롯을 비워 원본 코드로 돌아갑니다(`LoadFailed`).
- 크래시 롤백: 패치를 올리기 직전에 실행 중 표시를 쓰고, 30 초(`HotfixRuntime.StableSeconds`) 살아 있거나 정상 종료하면 지웁니다. 같은 패치로 안정되기 전에 끝난 실행이 3 번(`CrashThreshold`) 연달아 이어지면 그 패치를 끄고 코드 슬롯(active·previous)을 비워 원본 코드로 돌아갑니다(`RolledBack`). 이전 패치로 되돌리지 않습니다 — 이전 슬롯은 부팅 하한보다 옛 매니페스트라 올릴 수 없기 때문입니다. 꺼진 패치 목록은 남겨 같은 패치를 다시 받지 않고, 서버가 고친 새 패치를 올리면 다음 확인에서 받습니다. 이미 꺼진 패치도 같은 경로를 거칩니다. 실패 수는 "연속" 값이라 정상 종료·안정·백그라운드 전환으로 끝난 실행이 있으면 0 부터 다시 셉니다(백그라운드에서 OS 가 앱을 정리한 것은 세지 않음).
- 부팅 순서 주의: 패치는 `BeforeSceneLoad` 에 연결되므로 그보다 먼저 도는 코드(`SubsystemRegistration`·`AfterAssembliesLoaded` 의 `RuntimeInitializeOnLoadMethod`, 정적 생성자에서 부르는 코드)는 원본으로 동작합니다. `AfterAssembliesLoaded` 로 앞당기지 않은 이유는 그 시점에 `Application.persistentDataPath` 와 Resources(공개키 Trust Store) 사용이 플랫폼마다 보장되지 않기 때문입니다. PDB 는 에디터와 Development Build 에서만 읽습니다.
- 결과는 `HotfixRuntime.Status`(Applied, NoPatch, VerifyFailed, RolledBack, BuildMismatch, Unsupported …)로 봅니다.

**패치 만들기**

```csharp
//== 프로젝트 루트의 HotfixPatches/ (Assets 밖이라 게임 코드로 컴파일되지 않음)
public static class HeroFix
{
    [HotfixPatch(typeof(Hero), nameof(Hero.TakeHit))]
    private static void TakeHit(Hero self, int damage)          //== 인스턴스는 첫 인자 self(구조체는 ref self)
    {
        self._hp = Math.Max(0, self._hp - damage);              //== private 멤버도 평범하게 씀
    }
}
```

1. `Cocoa > Lib > Hotfix > 패치 빌드 (기준 빌드 선택)` → `HotfixBuilds/{빌드 ID}` 선택. 그 빌드의 DLL 을 모든 멤버를 연(publicize) 참조로 바꿔 Unity 에 들어 있는 Roslyn 으로 컴파일한 뒤(`-utf8output`), Cecil 로 다시 씁니다.
   - private 접근을 `__HotfixAccess` 호출로 바꾸고(구조체를 지역 변수·`ref self` 에 바로 만드는 private 생성자 호출은 `call N_` 뒤 `stobj`, 구조체 필드 쓰기·`+=` 는 주소에 바로, readonly 필드가 기본 타입·readonly struct 일 때의 멤버 호출은 getter 값 복사본의 주소로), 진입 타입 `CocoaHotfixPatchEntry.Apply()` 를 만듭니다. Apply 는 대상 어셈블리의 빌드 ID 를 모두 대조한 뒤(다르면 아무것도 대입하지 않고 -1) 슬롯에 직접 대입합니다(리플렉션 없음).
   - 거부: 원본과 다른 시그니처, 기준 빌드에 없는 멤버(제네릭 타입의 `T` 가 든 서명 — `Singleton<GameManager>.Instance` 등 — 은 정의와 위치로 맞춰 찾음), 패치당 메서드 수 상한(기본 50), 금지 호출 — 리플렉션(`System.Reflection.*`, 반환·인자에 리플렉션 타입이 있는 호출, `Type.GetMethod`·`get_Assembly` 같은 `System.Type`·`System.Delegate` 멤버, `System.Linq.Expressions.*`), P/Invoke·calli·엔진(UnityEngine·System) 밖의 InternalCall, `dynamic`(`Microsoft.CSharp.*`, `CallSite`, `System.Dynamic.*`), `MemoryMarshal`·`CollectionsMarshal`·`RuntimeHelpers.GetUninitializedObject`, 이름 문자열로 타입·객체를 만드는 `ScriptableObject.CreateInstance(string)`·`AddComponent(string)`, `AndroidJavaObject` 류, 직렬화(`System.Runtime.Serialization.*` — BinaryFormatter 로 델리게이트를 되살리는 우회), `TypeDescriptor`·`PropertyDescriptor`, `Unity.Collections.LowLevel.Unsafe`, 이름 문자열로 부르는 `SendMessage`·`BroadcastMessage`·`Invoke`·`InvokeRepeating`·문자열 `StartCoroutine`/`StopCoroutine`, 스레드 만들기·시작, Marshal·GCHandle 포인터 변환, 네트워크(`UnityEngine.WWW` 포함), 프로세스, 결제·광고·인증·보안 API(서드파티 SDK 기본 목록: `MaxSdk*`, `GoogleMobileAds`, `UnityEngine.Advertisements`, `IronSource*`, `Unity.Services.LevelPlay`, `Facebook.Unity`, `UnityEngine.Purchasing`, `Google.Play.Billing`, `GooglePlayGames`, `AppleAuth`, `Firebase.Auth` — 그 밖의 SDK 는 설정 `추가 금지 호출` 에 네임스페이스를 적으세요), Patch·Hotfix 기반 코드, 설정의 금지 이름이 든 멤버와 추가 금지 목록. `typeof(X)`(GetTypeFromHandle), `typeof(X).Name`, `GetCustomAttribute<T>` 계열, `Thread.Sleep`, `GCHandle.Alloc` 은 허용합니다. 금지 규칙과 금지 이름은 호출 대상만이 아니라 참조에 나오는 모든 타입(제네릭 인자 — `new Lazy<금지 타입>()` 같은 우회, 16 단계를 넘는 중첩은 거부, 필드·반환·매개변수 타입, 배열·ref 안쪽)과 패치의 지역 변수·필드·시그니처 타입에도 적용합니다. 금지 이름은 메서드·필드 이름과 선언 타입부터 바깥 타입까지의 이름 단위로 봅니다(네임스페이스는 보지 않음 — 주입 쪽보다 좁은 규칙). 직접 참조와 타입 인자는 검사하지만, 게임 코드나 Unity API(`Object.Destroy`, `enabled` 등)를 거쳐 금지 대상에 간접으로 영향을 주는 것은 막지 못합니다. InternalCall 은 엔진·런타임 어셈블리(UnityEngine*, mscorlib, netstandard, System*)의 것만 허용하고, 호출 대상을 찾지 못하면 거부합니다(닫힌 쪽).
   - `<Module>` 의 메서드(모듈 초기화 `.cctor`)와 포인터 코드(포인터·고정 지역 변수, 포인터 인자·반환, `localloc`·`cpblk`·`initblk`)는 거부합니다.
   - 통로로 바꿀 수 없는 접근도 거부합니다: `volatile` 필드, readonly 필드에 쓰기·주소 얻기, 슬롯·통로 필드에 직접 쓰기. 본문에 명령어를 끼우기 전에 짧은 분기를 넓히고, 끝나면 범위 안의 것을 다시 줄입니다.
   - 빌드 전에 이전 결과(DLL, publish.json)를 지우고, 기준 빌드의 Development 여부에 맞춘 정의 기호와 기준 빌드의 API 호환 수준(hotfix-map 에 기록)에 맞는 시스템 참조로 컴파일합니다. 생성한 publish.json 은 최상위 buildId 를 비우고 code 항목에만 buildId 를 둡니다(같은 매니페스트의 데이터 항목이 다른 빌드에서 막히지 않게). publicize 한 참조는 본문을 비운 참조 전용 DLL 입니다.
   - **명세는 채널 전체입니다.** 매니페스트는 채널의 스냅숏이라 code 항목만 든 명세를 게시하면 그 채널의 config·table·catalog 항목과 인라인 설정·킬 스위치가 철회됩니다. 그래서 그 자리에 이전 `publish.json` 이 있으면 code 항목만 이번 빌드 것으로 바꾸고 나머지(채널, appId, 다른 항목, 설정, 킬 스위치, 만료 일수)는 그대로 두며 sequence 는 0(출력 폴더의 기존 게시본 + 1)으로 둡니다. 이전 명세가 없으면 code 항목만 든 명세를 쓰고 경고하므로, 지금 게시 중인 명세와 합친 뒤 게시하세요. 빌드가 실패하면 이전 명세는 `publish.json.previous` 로 옮겨 두고 다음 성공 때 다시 합칩니다.
2. 결과 폴더의 `publish.json` 으로 서명·게시합니다(개발: 메뉴, 출시: CLI). sequence 는 기존 게시본 기준으로 오르며, 출시용 CLI 는 이전 게시본이 없는 출력 폴더면 sequence 를 명세에 직접 적어야 합니다. 서명 직전에 항목의 buildId 로 기준 빌드 폴더를 찾아 다시 검사하므로(진입 메서드가 생성기가 만드는 순서 그대로인지, 패치 메서드와 슬롯 델리게이트 시그니처가 맞는지 포함), 서명하는 PC 에도 그 빌드의 `HotfixBuilds` 폴더와 `store/` 가 있어야 합니다.
3. `Cocoa > Lib > Hotfix > 바뀐 함수 찾기 (Suggest Patch Targets)`: 기준 빌드 이후 소스에서 바뀐 주입 함수를 원래 IL 해시로 찾아 목록과 패치 스텁(원본 소스 본문 복사, `.cs.txt`)을 `HotfixPatches/Suggested/` 에 만듭니다. 스텁은 사람이 다듬어야 합니다. 기준 빌드는 지금과 같은 버전의 라이브러리로 만든 것이어야 합니다(IL 해시 형식이 바뀌면 모든 함수가 바뀐 것으로 보이므로 다시 빌드하세요).
4. 에디터 시험: 설정 `에디터에서도 주입(실험적)` 을 켜고 `에디터에서 패치 시험 (서명 없음)` 을 누르면 Play 모드에서 서명 없이 바로 적용합니다(`UNITY_EDITOR` 전용 경로). 에디터 주입은 스크립트 컴파일이 모두 끝난 뒤(`compilationFinished`) Library/ScriptAssemblies 의 DLL 에 하며, Unity 가 그 뒤에 DLL 을 다시 쓰면 주입이 사라집니다(도메인을 다시 읽은 뒤 표식이 없으면 경고). 테스트 어셈블리(TestRunner·nunit 참조)와 에디터 전용 어셈블리는 주입하지 않습니다. 더 이상 주입하지 않게 된 어셈블리의 기록(`*.hotfix-map.json`)은 지우고, 읽지 못한 기록(다른 프로세스가 쓰는 중 등)은 지우지 않고 건너뜁니다.

- 샘플: CocoaLib > Samples > `Hotfix (버그 → 패치 → 다음 실행에서 고쳐짐)`.

**IL2CPP (HybridCLR)**

IL2CPP 는 실행 중에 IL 을 돌릴 수 없어, 패치 DLL 은 [HybridCLR](https://github.com/focus-creative-games/hybridclr_unity) 인터프리터로 실행합니다. 범위는 지금 방식 그대로입니다: `[Hotfixable]` 함수에 심은 분기 + 패치 DLL. HybridCLR 의 "핫업데이트 어셈블리 통째 교체" 는 쓰지 않으며 HybridCLR 설정의 핫업데이트 어셈블리 목록은 비워 둡니다(빌드 때 HybridCLR 가 "No hot update modules configured" 경고를 남기는 것은 정상).

1. `Cocoa > Lib > Hotfix > HybridCLR 설치 (IL2CPP 핫픽스)` — 검증한 `com.code-philosophy.hybridclr` 10.0.0 을 git URL(`https://github.com/focus-creative-games/hybridclr_unity.git#v10.0.0`, git 필요)로 설치하고, 스크립트가 다시 컴파일된 뒤 `HybridCLR/Installer...` 창을 열지 묻습니다. 그 창에서 **Install** 을 눌러 libil2cpp 를 설치합니다(패키지를 올린 뒤에도 다시). 패키지 버전이 10.x(`[10.0.0,11.0.0)`)일 때 정의 기호 `COCOALIB_HYBRIDCLR` 로 런타임 실행기 `CocoaLib.Hotfix.HybridCLR` 와 에디터 연동 `CocoaLib.Hotfix.Editor.HybridCLR` 이 컴파일됩니다. 지원 Unity 는 HybridCLR 10.0.0 이 지원하는 2022.3 / 6000.0 / 6000.3 입니다.
2. 스크립팅 백엔드를 IL2CPP 로 두고, HybridCLR 설정(`HybridCLR/Settings...`)의 enable 이 켜져 있어야 주입합니다. HybridCLR 를 켠 빌드는 주입한 어셈블리에 표시(`__HotfixHybridClr`)가 들어가고, 런타임 HybridCLR 실행기는 이 표시가 있는 빌드에서만 패치를 올립니다(HybridCLR 를 끈 채 빌드하면 `Unsupported` 로 원본 코드). `Project Settings > Cocoa Lib > Hotfix` 에 상태(설치됨 / Installer 필요 / enable / 결정적 컴파일 / 빌드 준비 기록)가 나옵니다.
3. **출시 빌드 직전에 항상** `Cocoa > Lib > Hotfix > HybridCLR 빌드 준비 (Generate All)` 를 실행하고(Development 여부 등 빌드 설정을 먼저 맞춘 뒤 — Development Build·Script Debugging 등 빌드 옵션은 Build Settings 와 CI 의 `BuildPlayer` 옵션(`BuildOptions`)에서 같게 둡니다. 임시 빌드는 Build Settings 값으로 돌고 출시 빌드와 지문이 같아야 하기 때문입니다), 그 사이에 코드·설정을 바꾸지 말고 바로 출시 빌드를 합니다. HybridCLR `PrebuildCommand.GenerateAll` 은 잘라낸 AOT DLL 을 얻으려고 임시 플레이어 빌드(출력 `Temp/HybridCLR/StrippedAOTDllsTempProj`)를 하고, 그 AOT DLL 의 델리게이트(주입한 슬롯 포함)로 IL2CPP → 인터프리터 브리지 함수(`MethodBridge.inc`)를 만듭니다. 브리지가 지금 빌드와 맞지 않으면 패치를 적용한 뒤 `ExecutionEngineException`(NotSupportNative2Managed 등)이 납니다. 그래서 임시 빌드에서는 주입만 하고 기준 빌드로 보관하지 않으며, 그 빌드의 플레이어 지문(모든 스크립트 DLL 의 MVID, Unity 버전, 백엔드, 플랫폼, Development, HybridCLR)과 진단용 슬롯 시그니처를 `Library/CocoaHotfix/hybridclr-bridge-slots.json` 에 기록합니다. 출시 빌드는 지문이 **같아야** 하고(Generate/All 뒤에 바뀐 코드·구조체 레이아웃·설정을 모두 잡음), 대상이 같고, 임시 빌드가 끝까지 돌아 주입했고, `MethodBridge.inc` 가 기록 뒤에 만들어졌고 브리지 함수(`__N2M_`)가 들어 있어야 통과합니다. 우리 메뉴로 실행했으면 끝난 직후의 `MethodBridge.inc` 해시도 적어 두어, 그 뒤 다른 대상으로 MethodBridge 만 다시 만든 경우도 잡습니다. 어긋나면 빌드를 멈춥니다(설정 `브리지 검사(출시 빌드)`, 끄면 경고만). MVID 비교는 Unity 의 결정적 컴파일(Player Settings > Use Deterministic Compilation, 기본 켬)을 전제로 하므로 꺼져 있으면 경고합니다. HybridCLR 는 임시 빌드 **뒤에** AOT 제네릭 참조 파일(HybridCLR 설정의 출력 경로, 기본 `Assets/HybridCLR/Generate/AOTGenericReferences.cs`)을 쓰는데 이 파일도 플레이어 스크립트라, 처음 실행했거나 내용이 바뀐 실행 직후에는 지문이 달라집니다. 이때는 메뉴가 한 번 더 실행하라고 알리므로 스크립트 컴파일이 끝난 뒤 다시 실행하세요.
4. 출시 빌드가 끝나면 HybridCLR 가 모아 둔 잘라낸 AOT DLL(`Library/HybridCLR/AssembliesPostIl2CppStrip/{대상}`)을 그 기준 빌드에 보관합니다(`HotfixBuilds/store/` 와 `aot-metadata.json`, 대상별). 다른 빌드의 DLL 을 섞지 않도록 그 빌드에서 주입·보관한 기준 빌드에만 넣습니다.
5. 패치 빌드: 패치가 AOT 빌드에 인스턴스화되지 않은 제네릭 조합(예: `List<패치의 구조체>`, `Dictionary<int, 게임 구조체>`)을 쓰면 그 제네릭 정의가 든 AOT 어셈블리의 메타데이터를 보충해야 합니다. 패치 빌더는 재작성한 패치의 시그니처·필드·지역 변수·명령어에 나오는 제네릭 인스턴스(중첩 포함)의 정의 어셈블리를 형식 전달까지 따라가 고르고(보관본에 없는 netstandard 같은 facade 는 HybridCLR 패키지의 `Data~/NetStandard` 와 Unity 설치 폴더의 Facades 에서 찾음), `patch/aotmeta/{어셈블리}.dll` 과 code 항목 `aotmeta.{어셈블리}` 로 게시 명세에 넣습니다. 재작성기가 만든 진입 타입의 슬롯 델리게이트 인스턴스는 AOT 에 이미 있어 빼지만, 패치가 BCL 제네릭(`List<T>`, `Func<T>` 등)을 쓰면 `mscorlib` 이 거의 늘 들어갑니다. 설정 `AOT 메타데이터 줄이기` 가 켜져 있으면 HybridCLR `AOTAssemblyMetadataStripper` 로 제네릭이 아닌 메서드 본문을 지우고, 항목 상한 `AOT 메타데이터 상한(바이트)`(기본 16MB)을 넘으면 패치 빌드가 실패합니다. 정의 어셈블리를 보관본에서 찾지 못하거나, 보관본이 없는 HybridCLR 기준 빌드에서 패치가 다른 어셈블리의 제네릭을 쓰면 패치 빌드가 실패합니다(조용히 빠지면 실행 중 예외). 고른 항목별 크기와 기기 메모리 추정(보충한 메타데이터는 파일 크기의 약 6 배 메모리를 쓰고 앱을 끌 때까지 해제되지 않음)을 콘솔과 패치 보고서에 남깁니다.
6. 서명 직전 검사: `aotmeta` 항목은 그 기준 빌드에 보관한 AOT DLL 과 해시가 같거나, 그것을 메타데이터만 남긴 결과와 같아야 서명합니다(서명하는 PC 에도 HybridCLR 와 `HotfixBuilds/store/` 가 있어야 함). 보충한 메타데이터의 제네릭 메서드 본문은 인터프리터가 실행하므로 이름만 보고 임의 DLL 을 받지 않습니다. HybridCLR 기준 빌드의 패치 DLL 은 public 이 아닌 AOT 메서드를 직접 부르는지도 봅니다(아래 제약).
7. 받기·부팅: 같은 빌드의 패치 DLL 을 받지 않으면(크래시 롤백으로 꺼짐, 크기 초과 등) `aotmeta` 항목도 받지 않습니다. IL2CPP 플레이어에서 `HybridClrHotfixAssemblyLoader` 가 `SubsystemRegistration` 에 기본 실행기로 등록됩니다(`HotfixRuntime.Loader` 에 직접 넣은 실행기가 있으면 그것이 먼저). 서명된 매니페스트가 이 빌드에 요구하는 `aotmeta` 는 전부 받아 두었고 해시가 맞아야 하며(하나라도 빠지면 `LoadFailed`, 해시가 다르면 `VerifyFailed` — 패치를 올리지 않음), 패치보다 먼저 `RuntimeApi.LoadMetadataForAOTAssembly(바이트, HomologousImageMode.SuperSet)` 로 보충합니다(이미 보충한 어셈블리는 성공으로 봄). SuperSet 은 HybridCLR 문서의 기본 권장이며, 보내는 바이트는 서명과 해시로 이미 고정됩니다. 보충에 실패하면 패치를 올리지 않고 원본 코드로 동작합니다(`LoadFailed`). Mono 실행기는 `aotmeta` 항목을 읽지 않습니다. 런타임 상한은 `HotfixPatchHandler.MaxAotMetadataBytes`(기본 16MB)입니다.

- HybridCLR 는 인터프리터 → AOT 호출용 브리지를 public 이 아닌 비제네릭 메서드에는 만들지 않습니다(제네릭 메서드와 제네릭 타입의 메서드는 인스턴스별로 만듦). 그래서 HybridCLR 기준 빌드에서는 주입기가 제네릭이 아닌 타입의 internal·protected internal 비제네릭 메서드·생성자·프로퍼티 접근자에도 private 과 같은 범위 규칙(통로 범위)으로 통로(`M_`/`N_`)를 만들고, 패치 빌더는 그런 메서드 호출을 통로로 바꿉니다. internal 제네릭 메서드(`internal T Get<T>()`)와 제네릭 타입의 internal 메서드(`Pool<T>.Return`)는 그대로 직접 부릅니다. 통로가 없으면(통로 범위 밖) 패치 빌드가 실패하므로 그 메서드를 public 으로 바꾸거나 통로 범위를 넓히세요. 통로는 가상 메서드를 가상 호출로 부르므로, 패치 안 파생 타입의 `base.메서드()` 처럼 통로로 바꿔야 하는 가상 메서드의 base 호출은 패치 빌드 오류입니다(그 메서드를 public 으로). 필드 접근은 브리지가 필요 없어 그대로입니다. Mono 기준 빌드는 바뀌지 않습니다.
- HybridCLR 제약: 패치 코드의 `[RuntimeInitializeOnLoadMethod]`, extern/DllImport, Marshal 구조체 직렬화, 인터프리터 코드 디버깅은 지원되지 않습니다(DllImport 등은 패치 검사가 이미 거부). 인터프리터 코드는 AOT 코드보다 느리므로 매 프레임 많이 불리는 함수의 패치는 성능을 확인하세요.
- iOS 는 HybridCLR 가 바꾼 libil2cpp 소스가 Xcode 프로젝트에 포함됩니다(HybridCLR 빌드 처리기가 함). Android·iOS 모두 같은 절차이며 대상마다 Generate/All 과 기준 빌드가 따로입니다.
- 위의 스토어 정책 경고가 그대로 적용됩니다. IL2CPP 로 빌드해도 인터프리터로 내려받은 코드를 실행한다는 점은 같습니다.

**제약**

- 실행기는 Mono, 또는 IL2CPP + HybridCLR 입니다. HybridCLR 가 없거나 꺼진 IL2CPP 빌드는 기본으로 주입을 건너뜁니다(설정 `HybridCLR 없이 IL2CPP 주입(측정용)` 으로 크기·빌드 시간만 잴 수 있음).
- 새 타입·메서드는 패치 DLL 안에 둘 수 있지만, 기존 타입에 필드나 멤버를 더하거나 시그니처를 바꿀 수는 없습니다. 생성자와 제네릭은 바꿀 수 없습니다.
- 패치 DLL 안의 타입에는 필드를 둘 수 있습니다(패치 타입의 정적 필드, 패치 안 보조 구조체·클래스의 필드 — 필드 타입에는 금지 규칙이 그대로 적용됨). 패치의 정적 상태는 저장되지 않아 앱을 다시 켜거나 패치가 바뀌면 처음 값으로 돌아갑니다.
- private 중첩 타입은 한 단계까지만 통로가 생깁니다. 주입한 메서드가 없는 타입의 private 멤버는 패치에서 쓸 수 없습니다.
- 보안: `InternalsVisibleTo("CocoaHotfixPatch")` 는 강력한 이름 없이 이름만으로 주어집니다. 기기를 장악한 사람(루팅·탈옥, 모드)은 이 이름의 어셈블리를 직접 올려 internal 멤버와 통로를 쓸 수 있지만, 이는 Mono 의 리플렉션으로 이미 가능한 수준입니다. 원격으로 코드가 들어오는 길은 서명된 매니페스트와 서명 직전 검사로만 막힙니다.

## 선택 모듈

아래 어셈블리는 해당 패키지가 설치돼 있을 때만 컴파일됩니다 (asmdef versionDefines).

| 어셈블리 | 필요 패키지 |
|---|---|
| `CocoaLib.Addressables` | `com.cysharp.unitask`, `com.unity.addressables` |
| `CocoaLib.Network` | `com.cysharp.unitask` |
| `CocoaLib.Push` | `com.cysharp.unitask` |
| `CocoaLib.Push.Firebase` | `com.cysharp.unitask`, `com.google.firebase.messaging` |
| `CocoaLib.Push.MobileNotifications` | `com.cysharp.unitask`, `com.unity.mobile.notifications` |
| `CocoaLib.Push.Network` | `com.cysharp.unitask` (CocoaLib.Network 사용) |
| `CocoaLib.Diagnostics.Network` | `com.cysharp.unitask` (CocoaLib.Network 사용) |
| `CocoaLib.Ads` | `com.cysharp.unitask` |
| `CocoaLib.Ads.AppLovin` | `com.cysharp.unitask`, `com.applovin.mediation.ads` |
| `CocoaLib.Reddot.Unity` | `com.unity.ugui` 2.0 이상 (TextMeshPro 포함) |
| `CocoaLib.SpriteAnimation.UI` | `com.unity.ugui` 2.0 이상 |
| `CocoaLib.Desktop.UI` | `com.unity.ugui` 2.0 이상 |
| `CocoaLib.Patch.Addressables` | `com.unity.addressables` 1.19 이상 |
| `CocoaLib.Hotfix.Editor.Cecil` | `com.unity.nuget.mono-cecil` (메뉴 `Cocoa > Lib > Hotfix > Mono.Cecil 설치`, 에디터 전용) |
| `CocoaLib.Hotfix.HybridCLR` | `com.code-philosophy.hybridclr` 10.x (메뉴 `Cocoa > Lib > Hotfix > HybridCLR 설치 (IL2CPP 핫픽스)` 뒤 `HybridCLR/Installer...` 에서 Install) |
| `CocoaLib.Hotfix.Editor.HybridCLR` | `com.code-philosophy.hybridclr` 10.x (에디터 전용) |
| `CocoaLib.Localization` | `com.unity.localization` 1.5 이상 (Addressables 포함, UniTask 가 있으면 UniTask 반환) |
| `CocoaLib.Localization.UI` | `com.unity.localization` 1.5 이상, `com.unity.ugui` 2.0 이상 |
| `CocoaLib.Localization.Editor` | `com.unity.localization` 1.5 이상 (에디터 전용) |
| `CocoaLib.Spine` | `com.esotericsoftware.spine.spine-unity` (UniTask 가 있으면 비활성 감시와 `WaitAsync` 사용) |
| `CocoaLib.Save.Newtonsoft` | `com.unity.nuget.newtonsoft-json` |
| `CocoaLib.Tweening.PrimeTween` | `com.kyrylokuzyk.primetween` |
| `CocoaLib.Tweening.DOTween` | `com.demigiant.dotween` (UPM 설치 시) |

UniTask 가 설치돼 있으면 코어의 `Factory.Preload`, `AsyncSingleton.InitializeAsync` 도 `Task` 대신 `UniTask` 를 반환합니다. .unitypackage 로 넣은 패키지는 버전 정보가 없어 versionDefines 가 동작하지 않으므로, Scripting Define Symbols 에 해당 심볼을 직접 추가하세요.

| 패키지 | 심볼 |
|---|---|
| UniTask | `COCOALIB_UNITASK` |
| Addressables | `COCOALIB_ADDRESSABLES` |
| Newtonsoft Json | `COCOALIB_NEWTONSOFT` |
| DOTween | `COCOALIB_DOTWEEN` |
| PrimeTween | `COCOALIB_PRIMETWEEN` |
| Firebase Messaging | `COCOALIB_FIREBASE_MESSAGING` |
| Mobile Notifications | `COCOALIB_MOBILE_NOTIFICATIONS` |
| Spine | `COCOALIB_SPINE`, 4.3 이상이면 `COCOALIB_SPINE_4_3_OR_NEWER` 도 |
| AppLovin MAX | `COCOALIB_APPLOVIN_MAX` |
| Localization | `COCOALIB_LOCALIZATION` |
| Mono.Cecil | `COCOALIB_CECIL` |
| HybridCLR | `COCOALIB_HYBRIDCLR` |

Localization 의 조회 모드 기호 `COCOALIB_LOCALIZATION_PRELOAD` 는 패키지 감지와 상관없이 직접 고르는 기호이며, 메뉴 `Cocoa > Lib > Localization > 조회 모드` 로 바꿉니다.

## 업데이트 배포

1. `package.json` 의 `version` 올리기, `CHANGELOG.md` 기록
2. 커밋 후 `git tag vX.Y.Z && git push origin main --tags`
