using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cocoa.Lib.Util;

#if COCOALIB_UNITASK
using LocalizationTask = Cysharp.Threading.Tasks.UniTask;
using BoolTask = Cysharp.Threading.Tasks.UniTask<bool>;
using BoolSource = Cysharp.Threading.Tasks.UniTaskCompletionSource<bool>;
using FrameAwaitable = Cysharp.Threading.Tasks.YieldAwaitable;
#else
using LocalizationTask = System.Threading.Tasks.Task;
using BoolTask = System.Threading.Tasks.Task<bool>;
using BoolSource = System.Threading.Tasks.TaskCompletionSource<bool>;
using FrameAwaitable = System.Runtime.CompilerServices.YieldAwaitable;
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// Unity Localization(com.unity.localization 1.5) 위에서 게임 코드가 쓰는 현지화 진입점입니다. 초기화, 언어 결정과 전환, 진행률, 문자열 조회를 한곳에서 다룹니다.
    /// </summary>
    /// <remarks>
    /// <para><b>두 가지 조회 모드</b></para>
    /// <para>
    /// 스크립팅 정의 기호 COCOALIB_LOCALIZATION_PRELOAD(플레이어 전체 기호, 메뉴 Cocoa/Lib/Localization 에서 켜고 끔)로 모드를 고릅니다.
    /// 켜진 모드의 조회 함수만 컴파일되고 다른 모드의 함수는 아예 존재하지 않습니다. 모드를 바꾸면 잘못 남은 호출이 컴파일 오류로 드러나, 동기와 비동기 조회가 섞이지 않습니다.
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// <b>미리 캐싱(PRELOAD)</b>: 초기화와 언어 전환 때 대상 테이블을 모두 읽어 table → key → 항목 사전으로 펼쳐 둡니다.
    /// Get, TryGet, Format, Contains 가 모두 동기이고, 일반 항목의 Get 은 Unity API 호출도 할당도 없는 사전 조회입니다.
    /// UI 를 그리는 코드 어디서나 await 없이 쓸 수 있는 대신, 전환 때 테이블 전체를 읽는 시간과 메모리를 씁니다. UI 문구처럼 작고 자주 쓰는 테이블에 맞습니다.
    /// </item>
    /// <item>
    /// <b>필요할 때 조회(기본)</b>: GetAsync, FormatAsync 가 필요한 순간 Unity 의 StringDatabase 에 묻습니다. 대체 언어 처리는 Unity 프로젝트 설정을 따릅니다.
    /// 스마트 문자열이 아닌 결과와 없는 키는 현재 언어 동안 캐시해, 같은 키를 다시 찾으면 Unity 를 거치지 않고 할당 없이 돌려줍니다(UniTask 는 UniTask.FromResult, Task 는 저장해 둔 완료된 Task).
    /// 초기화가 가볍고 메모리를 아끼지만 모든 조회가 비동기입니다.
    /// </item>
    /// </list>
    /// <para><b>초기화 경로</b></para>
    /// <para>
    /// ① LocalizationSettings.InitializationOperation 을 기다립니다(Settings).
    /// ② 시작 언어를 고릅니다(Language). 저장된 선택(SaveSelection) → 기기 언어(MatchSystemLanguage) → FallbackCode → 첫 번째 Locale 순서이며, 모두 LanguageMatcher.FindBest 로 사용 가능한 코드에 맞춥니다.
    /// ③ 등록된 ILanguagePreparer 를 차례로 실행합니다(Prepare). 초기화 중의 실패는 경고만 남기고 계속합니다.
    /// ④ 미리 캐싱 모드면 테이블을 읽고(Tables) ⑤ 사전으로 펼칩니다.
    /// ⑥ 데이터를 적용하고 SelectedLocale 을 바꾼 뒤 IsReady 를 켜고 LanguageInitialized 를 보내고, 준비기의 OnLanguageApplied 를 부릅니다.
    /// </para>
    /// <para><b>진행률 구간</b> (Value 는 작업 전체 기준 0~1, 줄어들지 않음)</para>
    /// <list type="bullet">
    /// <item>초기화, 미리 캐싱: Settings 0~0.20, Prepare 0.20~0.35, Tables 적재 0.35~0.90, 펼치기 0.90~1.0.</item>
    /// <item>초기화, 필요할 때 조회: Settings 0~0.60, Prepare 0.60~1.0.</item>
    /// <item>언어 전환, 미리 캐싱: Prepare 0~0.30, Tables 0.30~1.0. 필요할 때 조회: Prepare 0~1.0.</item>
    /// </list>
    /// <para>
    /// 진행률은 InitializeAsync, SetLanguageAsync 에 넘긴 IProgress 로 받거나 Progress 속성을 매 프레임 읽으면 됩니다.
    /// 테이블 적재는 모든 테이블(대체 언어 포함)을 한꺼번에 요청한 뒤 핸들들의 PercentComplete 평균으로 채우고, Detail 에 아직 끝나지 않은 테이블 이름을 넣습니다.
    /// 펼치기는 한 프레임에 약 4ms 를 넘기면 다음 프레임으로 나눠, 큰 테이블에서도 프레임이 크게 끊기지 않고 0.90~1.0 구간이 실제로 보입니다.
    /// 작업이 실패해도 마지막 보고는 (Ready, 1) 이므로 로딩 화면은 닫히며, 성공 여부는 반환값과 IsReady 로 확인합니다.
    /// </para>
    /// <para><b>언어 전환 규칙</b></para>
    /// <para>
    /// 전환은 한 번에 하나만 실행합니다. 기다리는 동안 더 새 요청이 오면 기다리던 요청은 아무 일도 하지 않고 false 를 돌려줍니다(마지막 요청 우선).
    /// 준비기가 실패하면 전환을 취소하고 지금 언어를 유지하며, 이미 새 언어를 준비한 준비기가 정리할 수 있도록 지금 언어 코드로 OnLanguageApplied 를 부릅니다. 새 언어의 데이터를 모두 만든 뒤에 참조 하나만 바꾸므로, 전환 도중의 조회는 항상 이전 언어의 완전한 데이터를 봅니다.
    /// 성공하면 LanguageChanged 를 보내고 한 프레임 뒤에 준비기의 OnLanguageApplied 를 부릅니다(화면이 새 언어로 다시 그려진 뒤 이전 폰트를 풀도록).
    /// </para>
    /// <code>
    /// // 부트 씬
    /// Localizer.AddPreparer(new FontPreparer());
    /// await Localizer.InitializeAsync(new LocalizationOptions { FallbackCode = "en" }, new Progress&lt;LocalizationProgress&gt;(p =&gt; loadingBar.value = p.Value));
    ///
    /// // 미리 캐싱 모드(COCOALIB_LOCALIZATION_PRELOAD)
    /// titleText.text = Localizer.Get("UI", "title");
    /// goldText.text = Localizer.Format("UI", "gold_format", gold);
    ///
    /// // 필요할 때 조회 모드
    /// titleText.text = await Localizer.GetAsync("UI", "title");
    ///
    /// // 설정 화면
    /// bool changed = await Localizer.SetLanguageAsync("ja");
    /// Localizer.LanguageChanged += code =&gt; RefreshAllTexts();
    /// </code>
    /// <para><b>참조로 조회</b></para>
    /// <para>
    /// 두 모드 모두 (string, string) 조회와 함께 (TableReference, TableEntryReference) 조회를 제공합니다. LocalizedString 필드가 저장한 참조(테이블 이름 또는 GUID, 키 이름 또는 키 ID)를 그대로 넘기면 됩니다.
    /// UI 컴포넌트 AutoLocalizedText, AutoLocalizedDropdown(CocoaLib.Localization.UI, TextMeshPro 필요)이 이 경로로 글자를 채웁니다.
    /// </para>
    /// <para><b>Unity 의 시작 언어 선택기와의 관계</b></para>
    /// <para>
    /// Localization Settings 의 Startup Locale Selectors 는 LocalizationSettings 초기화 중에 먼저 언어를 고르고, Localizer 는 초기화 ⑥ 에서 자기 결정으로 SelectedLocale 을 덮어씁니다.
    /// 그래서 선택기가 고른 언어의 테이블이 잠깐 읽히거나 Unity 컴포넌트가 그 언어로 한 번 그려질 수 있습니다.
    /// 선택기는 기본 구성으로 두되, Localizer 가 SaveSelection 으로 자기 선택을 따로 저장하므로 PlayerPrefLocaleSelector 는 빼는 것을 권합니다. 두 저장값이 어긋나면 시작할 때 다른 언어가 잠깐 보일 수 있습니다.
    /// </para>
    /// <para><b>도메인 리로드를 끈 에디터</b></para>
    /// <para>
    /// 플레이를 멈췄다 다시 시작하면 정적 상태를 비우고 세대 번호(epoch)를 올립니다. 이전 플레이에서 시작해 아직 기다리던 초기화, 전환, 조회는 깨어난 뒤 세대 번호가 달라졌음을 보고
    /// 정적 상태를 건드리지 않고 끝납니다. 이전 플레이의 Addressables 핸들은 이미 무효일 수 있으므로 놓지 않고 참조만 버립니다.
    /// </para>
    /// <para>모든 멤버는 메인 스레드에서만 다루세요. 실패는 예외 대신 로그와 반환값(false, 키 그대로)으로 알립니다.</para>
    /// </remarks>
    public static partial class Localizer
    {
        #region Nested Types

        //== 준비기 하나의 0~1 진행률을 전체 진행률의 한 조각으로 옮깁니다.
        //== 준비가 끝난 뒤 늦게 도착하는 보고(예: Progress<T> 가 다음 프레임에 전달)가 다음 준비기의 구간을 건드리지 않도록 끝나면 IsActive 를 끕니다.
        //== 이전 플레이의 준비기가 늦게 보고해도 새 플레이의 진행률을 건드리지 않도록 세대 번호도 확인합니다.
        private sealed class SliceProgress : IProgress<float>
        {
            private readonly float _from;
            private readonly float _to;
            private readonly string _detail;
            private readonly int _epoch;

            public bool IsActive;

            public SliceProgress(float from, float to, string detail, int epoch)
            {
                _from = from;
                _to = to;
                _detail = detail;
                _epoch = epoch;
                IsActive = true;
            }

            public void Report(float value)
            {
                if (!IsActive || _epoch != Localizer._epoch)
                {
                    return;
                }

                Localizer.ReportProgress(LocalizationStage.Prepare, Mathf.Lerp(_from, _to, Mathf.Clamp01(value)), _detail);
            }
        }

        #endregion

        #region Constants

        private const string LogTag = "[Localizer]";

        #endregion

        #region Fields

        private static readonly List<ILanguagePreparer> _preparers = new List<ILanguagePreparer>();

        //== 사용 가능한 Locale 과 그 코드. 같은 인덱스가 같은 언어이며 LocalizationSettings.AvailableLocales 의 순서를 따릅니다.
        private static readonly List<Locale> _locales = new List<Locale>();
        private static readonly List<string> _availableCodes = new List<string>();
        private static readonly ReadOnlyCollection<string> _availableCodesView = _availableCodes.AsReadOnly();

        //== 지금 실행 중인 작업(초기화 또는 전환)의 진행률을 받을 대상. 초기화에 늦게 합류한 호출자의 IProgress 도 여기 더합니다.
        private static readonly List<IProgress<LocalizationProgress>> _progressTargets = new List<IProgress<LocalizationProgress>>();

        private static LocalizationOptions _options;
        private static BoolSource _initSource;
        private static bool _isInitializing;
        private static bool _isReady;
        private static Locale _currentLocale;
        private static string _currentCode;
        private static LocalizationProgress _progress;

        //== 마지막 요청 우선 판정용. 요청마다 1 씩 늘리고, 차례를 기다리던 요청은 자기 번호가 최신이 아니면 물러납니다.
        private static int _latestRequestId;
        private static bool _isSwitching;

        //== 차례를 기다리는 요청 수. 같은 언어 빠른 경로는 실행 중인 전환도, 기다리는 요청도 없을 때만 씁니다.
        //== 전환이 막 끝나 _isSwitching 은 false 지만 기다리던 요청이 아직 깨어나지 않은 프레임에 빠른 경로가 true 를 돌려주면, 그 요청이 나중에 언어를 바꿔 마지막 요청 우선이 깨지기 때문입니다.
        private static int _waitingRequests;

        //== 언어가 적용될 때 알릴 UI 컴포넌트 목록. 공개 이벤트 대신 쓰는 이유는 ILocalizedTarget 설명을 보세요.
        private static readonly List<ILocalizedTarget> _targets = new List<ILocalizedTarget>();

        //== 알리는 동안 대상이 등록·해제돼도 순회가 깨지지 않도록 복사해 두는 버퍼. 대상 수가 늘 때만 다시 만듭니다.
        private static ILocalizedTarget[] _targetBuffer = new ILocalizedTarget[0];

        //== 플레이 세대 번호. 도메인 리로드를 끈 에디터에서 ResetStatics 가 올립니다. 비동기 흐름은 시작할 때 값을 잡고, await 뒤 달라졌으면 정적 상태를 건드리지 않고 끝냅니다.
        private static int _epoch;

        #endregion

        #region Events

        /// <summary>초기화가 끝나 첫 언어가 적용됐을 때 한 번 보냅니다. 인자는 언어 코드입니다.</summary>
        public static event Action<string> LanguageInitialized;

        /// <summary>SetLanguageAsync 로 언어가 바뀌었을 때 보냅니다. 초기화 때는 보내지 않습니다. 인자는 새 언어 코드입니다.</summary>
        public static event Action<string> LanguageChanged;

        //== 같은 어셈블리 묶음(CocoaLib.Localization.UI) 전용. 언어 데이터가 바뀐 직후, UI 컴포넌트에 알리기 바로 전에 부릅니다(초기화와 전환 모두).
        //== 언어별 폰트(LocalizedFonts)가 준비해 둔 폰트를 이 순간 현재 폰트로 올려, 글자와 폰트가 같은 프레임에 바뀌게 합니다.
        //== 준비기의 OnLanguageApplied 는 한 프레임 뒤에 오므로 이 용도에 늦습니다. 공개 ILanguagePreparer 계약은 바꾸지 않으려고 내부 훅으로 둡니다.
        internal static event Action<string> BeforeTargetsNotified;

        #endregion

        #region Properties

        /// <summary>초기화가 끝나 조회할 수 있는지. 언어 전환 중에도 true 이며, 그동안은 이전 언어로 조회됩니다.</summary>
        public static bool IsReady
        {
            get { return _isReady; }
        }

        /// <summary>현재 언어 코드. AvailableCodes 의 값 중 하나이며 초기화 전에는 null 입니다.</summary>
        public static string CurrentCode
        {
            get { return _currentCode; }
        }

        /// <summary>사용 가능한 언어 코드. LocalizationSettings.AvailableLocales 의 순서를 따르며 초기화 때 한 번 만듭니다. 초기화 전에는 비어 있습니다.</summary>
        public static IReadOnlyList<string> AvailableCodes
        {
            get { return _availableCodesView; }
        }

        /// <summary>
        /// 마지막 작업(초기화 또는 언어 전환)의 진행 상황. 매 프레임 읽어 로딩 화면을 그릴 수 있습니다.
        /// </summary>
        /// <remarks>
        /// 작업이 실패해도 마지막 값은 (Ready, 1) 이며 넘긴 IProgress 에도 같은 값을 마지막으로 보고합니다. 로딩 화면이 멈추지 않게 하기 위해서입니다.
        /// 그래서 Stage 가 Ready 라고 성공한 것은 아닙니다. 성공 여부는 반환값과 IsReady 로 확인하세요.
        /// </remarks>
        public static LocalizationProgress Progress
        {
            get { return _progress; }
        }

        #endregion

        #region Public API - Lifecycle

        /// <summary>
        /// Unity Localization 을 기다리고 시작 언어를 정해 적용합니다. 실패해도 예외를 던지지 않으며, 끝난 뒤 IsReady 로 결과를 확인하세요.
        /// </summary>
        /// <remarks>
        /// 진행 중에 다시 부르면 새 작업을 만들지 않고 같은 작업을 함께 기다립니다. 이때 넘긴 options 는 무시하고(경고) progress 는 진행률 대상에 더합니다.
        /// 이미 끝났으면 바로 돌아가며, 다른 options 를 넘기면 역시 무시하고 경고합니다. 실패했으면 다음 호출에서 처음부터 다시 시도합니다.
        /// </remarks>
        public static async LocalizationTask InitializeAsync(LocalizationOptions options = null, IProgress<LocalizationProgress> progress = null)
        {
            if (_isReady)
            {
                WarnIgnoredOptions(options, "이미 초기화가 끝나");
                if (progress != null)
                {
                    SafeReport(progress, _progress);
                }

                return;
            }

            if (_initSource != null)
            {
                //== 진행 중인 초기화에 합류합니다. 같은 작업을 두 번 돌리면 준비기와 테이블 적재가 겹칩니다.
                WarnIgnoredOptions(options, "이미 초기화가 진행 중이라");
                if (progress != null)
                {
                    _progressTargets.Add(progress);
                    SafeReport(progress, _progress);
                }

                BoolSource pending = _initSource;
                await pending.Task;
                return;
            }

            int epoch = _epoch;
            BoolSource source = new BoolSource();
            _initSource = source;
            _isInitializing = true;
            _options = options ?? new LocalizationOptions();
            BeginOperation(progress);

            //== 정리는 finally 에 둡니다. catch 안의 정리 코드가 다시 예외를 던져도 _isInitializing 이 남거나 기다리던 호출자가 영원히 깨지 않는 일이 없게 하기 위해서입니다.
            bool success = false;
            try
            {
                try
                {
                    success = await RunInitializeAsync(epoch);
                }
                catch (Exception e)
                {
                    if (epoch == _epoch)
                    {
                        Log.Error($"{LogTag} 초기화 중 예외 발생: {e}", LogColor.Red);
                        SafeDiscardPendingData();
                    }
                }
            }
            finally
            {
                try
                {
                    //== 이전 플레이에서 시작한 초기화면 새 플레이의 상태는 건드리지 않고, 이 작업을 기다리던 호출자만 깨웁니다.
                    if (epoch == _epoch)
                    {
                        if (!success)
                        {
                            //== 로딩 화면이 멈추지 않도록 실패해도 마지막 보고를 보냅니다. 성공 여부는 IsReady 로 구분합니다.
                            ReportProgress(LocalizationStage.Ready, 1f, null);
                        }

                        EndOperation();
                        _isInitializing = false;
                        if (!success)
                        {
                            //== 다음 호출이 처음부터 다시 시도할 수 있게 비웁니다. 기다리던 호출자는 지역 변수로 잡은 source 로 깨어납니다.
                            _initSource = null;
                        }
                    }
                }
                finally
                {
                    source.TrySetResult(success && epoch == _epoch);
                }
            }
        }

        /// <summary>
        /// 언어를 바꿉니다. 바꿨거나 이미 그 언어면 true, 모르는 코드, 준비기 실패, 더 새 요청에 밀림, 초기화 실패면 false 입니다.
        /// </summary>
        /// <remarks>
        /// <para>code 는 LanguageMatcher.FindBest 로 사용 가능한 코드에 맞춥니다. 그래서 "es" 로 "es-ES" 를 고를 수 있으며, 실제로 적용된 코드는 CurrentCode 로 확인하세요.</para>
        /// <para>초기화가 진행 중이면 끝날 때까지 기다립니다. InitializeAsync 를 부르지 않은 상태면 오류를 남기고 false 입니다.</para>
        /// <para>
        /// 전환은 한 번에 하나만 실행합니다. 앞 전환이 끝나기를 기다리는 동안 더 새 요청이 오면 이 요청은 아무 일도 하지 않고 false 를 돌려줍니다.
        /// 이미 실행을 시작한 전환은 더 새 요청이 와도 끝까지 마친 뒤 다음 요청에 차례를 넘깁니다.
        /// 초기화가 끝난 뒤의 모르는 코드는 차례를 받기 전에 바로 false 로 돌아가므로 기다리던 다른 요청을 밀어내지 않습니다.
        /// 이미 적용된 언어도 실행 중인 전환과 기다리는 요청이 없으면 바로 true 로 돌아갑니다. 그렇지 않으면 차례를 기다려, 앞 요청이 바꾼 언어를 다시 이 언어로 되돌립니다.
        /// </para>
        /// <para>
        /// 준비기가 실패하면 전환을 취소하고, 이미 새 언어를 준비한 준비기가 정리할 수 있도록 지금 언어 코드로 OnLanguageApplied 를 부릅니다.
        /// </para>
        /// <para>
        /// 실패는 대부분 데이터를 바꾸기 전(코드 확인, 준비기, 테이블 적재)에 일어나며, 그때는 현재 언어가 그대로 유지되고 false 를 돌려줍니다.
        /// 드물게 데이터와 CurrentCode 를 바꾼 뒤(SelectedLocale 설정 중 예외)에 실패하면 되돌리지 않습니다. 오류를 남기고 성공과 같은 마무리
        /// (선택 저장, LanguageChanged, 다음 프레임의 OnLanguageApplied)를 밟은 뒤 true 를 돌려줍니다. 이 경우 Unity 의 SelectedLocale 이 이전 언어로 남았을 수 있습니다.
        /// </para>
        /// </remarks>
        public static async BoolTask SetLanguageAsync(string code, IProgress<LocalizationProgress> progress = null)
        {
            int epoch = _epoch;

            //== 초기화가 끝났으면 사용 가능한 언어 목록이 고정이므로 요청 번호를 받기 전에 먼저 걸러 냅니다.
            //== 모르는 코드나 이미 적용된 언어 같은 의미 없는 호출이 기다리던 유효한 요청을 밀어내지 않게 하기 위해서입니다.
            if (_isReady)
            {
                int readyIndex = FindLocaleIndex(code);
                if (readyIndex < 0)
                {
                    Log.Warning($"{LogTag} 사용할 수 없는 언어 코드입니다: {code}", LogColor.Yellow);
                    return false;
                }

                if (!_isSwitching && _waitingRequests == 0 && ReferenceEquals(_locales[readyIndex], _currentLocale))
                {
                    return true;
                }
            }

            int requestId = ++_latestRequestId;

            if (!_isReady && !_isInitializing)
            {
                Log.Error($"{LogTag} InitializeAsync 를 먼저 호출하세요. 초기화되지 않은 상태에서는 언어를 바꿀 수 없습니다.", LogColor.Red);
                return false;
            }

            //== 초기화나 앞 전환이 끝날 때까지 프레임 단위로 기다립니다. 언어 전환은 드문 작업이라 대기열 대신 폴링으로 단순하게 둡니다.
            //== LanguageChanged 구독자 안에서 다시 SetLanguageAsync 를 불러도 여기서 다음 프레임으로 미뤄져 재진입하지 않습니다.
            _waitingRequests++;
            while (_isInitializing || _isSwitching)
            {
                if (requestId != _latestRequestId)
                {
                    _waitingRequests--;
                    return false;
                }

                await NextFrame();
                if (epoch != _epoch)
                {
                    return false;
                }
            }

            _waitingRequests--;

            if (requestId != _latestRequestId)
            {
                return false;
            }

            if (!_isReady)
            {
                Log.Warning($"{LogTag} 초기화가 실패해 언어를 바꿀 수 없습니다: {code}", LogColor.Yellow);
                return false;
            }

            int index = FindLocaleIndex(code);
            if (index < 0)
            {
                Log.Warning($"{LogTag} 사용할 수 없는 언어 코드입니다: {code}", LogColor.Yellow);
                return false;
            }

            if (ReferenceEquals(_locales[index], _currentLocale))
            {
                return true;
            }

            _isSwitching = true;
            BeginOperation(progress);
            Locale previousLocale = _currentLocale;
            bool success = false;

            //== 정리는 finally 에 둡니다. catch 안의 정리 코드가 다시 예외를 던져도 _isSwitching 이 true 로 남아 이후 전환이 모두 막히는 일이 없게 하기 위해서입니다.
            try
            {
                try
                {
                    success = await SwitchLanguageAsync(index, epoch);
                }
                catch (Exception e)
                {
                    if (epoch == _epoch)
                    {
                        Log.Error($"{LogTag} 언어 전환 중 예외 발생({code}): {e}", LogColor.Red);
                        if (ReferenceEquals(_currentLocale, previousLocale))
                        {
                            //== 데이터를 바꾸기 전의 실패입니다. 지금 언어를 유지하고, 준비기가 새 언어 리소스를 잡아 둔 채 남지 않게 지금 언어 기준으로 정리하게 합니다.
                            SafeDiscardPendingData();
                            NotifyLanguageApplied(_currentCode);
                        }
                        else
                        {
                            //== 데이터와 CurrentCode 를 이미 바꾼 뒤의 실패(SelectedLocale 설정, 선택 저장)입니다. 되돌리지 않고 성공의 마무리를 그대로 밟습니다.
                            //== LanguageChanged 없이 같은 프레임에 새 코드로 준비기를 부르면, 화면이 이전 언어인 채로 이전 리소스가 풀릴 수 있기 때문입니다.
                            success = await CompleteSwitchAsync(_currentCode, epoch);
                        }
                    }
                }
            }
            finally
            {
                //== 이전 플레이의 전환이면 새 플레이의 _isSwitching, 진행률 대상을 건드리지 않습니다.
                if (epoch == _epoch)
                {
                    if (!success)
                    {
                        //== 지금 언어는 그대로 쓸 수 있으므로 진행률을 완료 상태로 보고해, 로딩 화면이 멈추지 않게 합니다.
                        ReportProgress(LocalizationStage.Ready, 1f, null);
                    }

                    _isSwitching = false;
                    EndOperation();
                }
            }

            return success && epoch == _epoch;
        }

        #endregion

        #region Public API - Preparers

        /// <summary>
        /// 언어별 리소스 준비기를 등록합니다. 등록한 순서대로 실행합니다. 같은 인스턴스는 한 번만 등록됩니다.
        /// </summary>
        /// <remarks>초기화 전에 등록해야 첫 언어 준비에 참여합니다. 초기화 뒤에 등록하면 다음 전환부터 실행합니다.</remarks>
        public static void AddPreparer(ILanguagePreparer preparer)
        {
            if (preparer == null)
            {
                Log.Warning($"{LogTag} null 준비기는 등록할 수 없습니다.", LogColor.Yellow);
                return;
            }

            if (_preparers.Contains(preparer))
            {
                return;
            }

            _preparers.Add(preparer);
        }

        /// <summary>준비기 등록을 해제합니다. 등록돼 있었으면 true 입니다. 실행 중인 작업은 시작할 때의 목록을 그대로 씁니다.</summary>
        public static bool RemovePreparer(ILanguagePreparer preparer)
        {
            if (preparer == null)
            {
                return false;
            }

            return _preparers.Remove(preparer);
        }

        #endregion

        #region Public API - Language Matching

        /// <summary>
        /// 기기 언어(Application.systemLanguage)와 가장 가까운 사용 가능 코드를 돌려줍니다. 맞는 언어가 없거나 초기화 전이면 null 입니다.
        /// </summary>
        /// <remarks>초기화 전에 기기 언어 코드만 알고 싶으면 LanguageMatcher.ToCode(Application.systemLanguage) 를 쓰세요.</remarks>
        public static string MatchSystemLanguage()
        {
            if (_availableCodes.Count == 0)
            {
                return null;
            }

            string desired = LanguageMatcher.ToCode(Application.systemLanguage);
            if (desired == null)
            {
                return null;
            }

            return LanguageMatcher.FindBest(desired, _availableCodes);
        }

        #endregion

        #region Private Helpers - Flow

        //== 모든 await 뒤에서 세대 번호를 확인해, 이전 플레이의 흐름이 새 플레이의 정적 상태를 건드리지 않게 합니다.
        private static async BoolTask RunInitializeAsync(int epoch)
        {
            //== ① Unity Localization 설정 초기화
            ReportProgress(LocalizationStage.Settings, 0f, null);
            if (!LocalizationSettings.HasSettings)
            {
                Log.Error($"{LogTag} Localization Settings 에셋이 없습니다. Project Settings > Localization 에서 만들어 주세요.", LogColor.Red);
                return false;
            }

            bool settingsReady = await WaitHandleAsync(LocalizationSettings.InitializationOperation, LocalizationStage.Settings, 0f, InitSettingsEnd, null, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            if (!settingsReady)
            {
                Log.Error($"{LogTag} LocalizationSettings 초기화에 실패했습니다.", LogColor.Red);
                return false;
            }

            CollectAvailableLocales();
            if (_locales.Count == 0)
            {
                Log.Error($"{LogTag} 사용 가능한 Locale 이 없습니다. Localization Settings 의 Available Locales 를 확인하세요.", LogColor.Red);
                return false;
            }

            //== ② 시작 언어 결정
            ReportProgress(LocalizationStage.Language, InitSettingsEnd, null);
            int index = DecideInitialLocaleIndex();
            Locale locale = _locales[index];
            string code = _availableCodes[index];

            //== ③ 준비기. 초기화에서는 실패해도 계속합니다.
            await RunPreparersAsync(code, true, InitSettingsEnd, InitPrepareEnd, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            //== ④⑤ 미리 캐싱 모드의 테이블 적재와 펼치기. 필요할 때 조회 모드에서는 바로 끝납니다.
            await LoadLanguageDataAsync(locale, InitPrepareEnd, InitLoadEnd, 1f, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            //== ⑥ 적용. 데이터를 먼저 바꾼 뒤 SelectedLocale 을 바꿔, Unity 의 SelectedLocaleChanged 구독자가 Localizer 를 조회해도 새 언어를 보게 합니다.
            ApplyLanguageData();
            SetCurrent(locale, code);
            LocalizationSettings.SelectedLocale = locale;
            _isReady = true;
            ReportProgress(LocalizationStage.Ready, 1f, null);
            Log.Info($"{LogTag} 초기화 완료: {code}", LogColor.Green);

            RaiseLanguageEvent(BeforeTargetsNotified, code, nameof(BeforeTargetsNotified));
            NotifyTargets(true);
            RaiseLanguageEvent(LanguageInitialized, code, nameof(LanguageInitialized));
            NotifyLanguageApplied(code);
            return true;
        }

        private static async BoolTask SwitchLanguageAsync(int index, int epoch)
        {
            Locale locale = _locales[index];
            string code = _availableCodes[index];

            ReportProgress(LocalizationStage.Prepare, 0f, null);
            bool prepared = await RunPreparersAsync(code, false, 0f, SwitchPrepareEnd, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            if (!prepared)
            {
                Log.Warning($"{LogTag} 준비기가 실패해 언어 전환을 취소합니다. 현재 언어({_currentCode})를 유지합니다: {code}", LogColor.Yellow);

                //== 실패 전에 새 언어를 준비한 준비기가 그 리소스를 풀 수 있도록, 지금 언어 기준으로 OnLanguageApplied 를 부릅니다("이 언어 말고는 모두 놓아도 됨").
                NotifyLanguageApplied(_currentCode);
                return false;
            }

            //== 새 언어의 데이터를 모두 만든 뒤에 한 번에 바꿉니다. 그 전까지의 조회는 이전 언어의 완전한 데이터를 봅니다.
            await LoadLanguageDataAsync(locale, SwitchPrepareEnd, SwitchLoadEnd, 1f, epoch);
            if (epoch != _epoch)
            {
                return false;
            }

            ApplyLanguageData();
            SetCurrent(locale, code);
            LocalizationSettings.SelectedLocale = locale;

            Log.Info($"{LogTag} 언어 전환 완료: {code}", LogColor.Green);
            return await CompleteSwitchAsync(code, epoch);
        }

        //== 언어를 바꾼 뒤의 마무리입니다. 성공 경로와, 데이터를 바꾼 뒤 예외가 난 경로가 함께 씁니다.
        //== 선택 저장도 여기서 하므로 SelectedLocale 설정에서 예외가 난 경로도 똑같이 저장합니다. 저장 실패는 기록만 하고 마무리를 계속합니다.
        private static async BoolTask CompleteSwitchAsync(string code, int epoch)
        {
            if (_options.SaveSelection)
            {
                try
                {
                    PlayerPrefs.SetString(GetSelectionKey(), code);
                    PlayerPrefs.Save();
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 언어 선택 저장 실패({code}): {e}", LogColor.Red);
                }
            }

            ReportProgress(LocalizationStage.Ready, 1f, null);
            RaiseLanguageEvent(BeforeTargetsNotified, code, nameof(BeforeTargetsNotified));
            NotifyTargets(false);
            RaiseLanguageEvent(LanguageChanged, code, nameof(LanguageChanged));

            //== 구독자가 다시 그린 화면이 한 번 렌더링된 뒤에 이전 언어 리소스를 풀도록 한 프레임 기다립니다.
            await NextFrame();
            if (epoch != _epoch)
            {
                return false;
            }

            NotifyLanguageApplied(code);
            return true;
        }

        //== catch 안에서 부르는 정리입니다. 여기서 다시 예외가 나도 바깥 정리(finally)가 막히지 않게 삼키고 남깁니다.
        private static void SafeDiscardPendingData()
        {
            try
            {
                DiscardPendingData();
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 대기 중인 언어 데이터 정리 중 예외 발생: {e}", LogColor.Red);
            }
        }

        //== 준비기를 등록 순서대로 하나씩 실행합니다. 구간 [from, to] 를 준비기 수로 똑같이 나눠 각자 0~1 로 보고하게 합니다.
        //== isInit 이면 실패를 경고로만 남기고 계속하며 항상 true 를, 아니면 첫 실패에서 false 를 돌려줍니다. 세대가 바뀌면 바로 false 입니다.
        private static async BoolTask RunPreparersAsync(string code, bool isInit, float from, float to, int epoch)
        {
            if (_preparers.Count == 0)
            {
                ReportProgress(LocalizationStage.Prepare, to, null);
                return true;
            }

            //== 실행 중에 Add/RemovePreparer 가 불려도 목록이 바뀌지 않게 복사합니다. 언어 전환 때만 만드는 배열이라 할당은 문제되지 않습니다.
            ILanguagePreparer[] snapshot = _preparers.ToArray();
            float span = (to - from) / snapshot.Length;
            for (int i = 0; i < snapshot.Length; i++)
            {
                ILanguagePreparer preparer = snapshot[i];
                string name = preparer.GetType().Name;
                float sliceFrom = from + span * i;
                SliceProgress slice = new SliceProgress(sliceFrom, sliceFrom + span, name, epoch);
                ReportProgress(LocalizationStage.Prepare, sliceFrom, name);

                bool succeeded;
                try
                {
                    succeeded = await preparer.PrepareAsync(code, slice);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 준비기 {name} 에서 예외 발생({code}): {e}", LogColor.Red);
                    succeeded = false;
                }
                finally
                {
                    slice.IsActive = false;
                }

                if (epoch != _epoch)
                {
                    return false;
                }

                if (!succeeded)
                {
                    if (!isInit)
                    {
                        return false;
                    }

                    //== 폰트 하나 때문에 게임이 시작되지 못하면 안 되므로 초기화에서는 계속합니다.
                    Log.Warning($"{LogTag} 준비기 {name} 가 실패했지만 초기화는 계속합니다: {code}", LogColor.Yellow);
                }
            }

            ReportProgress(LocalizationStage.Prepare, to, null);
            return true;
        }

        //== code 가 null 이면(초기화 전 실패) 부르지 않습니다.
        private static void NotifyLanguageApplied(string code)
        {
            if (_preparers.Count == 0 || code == null)
            {
                return;
            }

            //== 준비기마다 예외를 잡으므로 이 메서드는 catch 안에서 불러도 다시 예외를 던지지 않습니다.
            ILanguagePreparer[] snapshot = _preparers.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i].OnLanguageApplied(code);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 준비기 {snapshot[i]?.GetType().Name} 의 OnLanguageApplied 에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        private static void SetCurrent(Locale locale, string code)
        {
            _currentLocale = locale;
            _currentCode = code;
#if !COCOALIB_LOCALIZATION_PRELOAD
            //== 필요할 때 조회 모드의 캐시 서식 경로만 씁니다. 미리 캐싱 모드는 언어 데이터에 CultureInfo 를 따로 둡니다.
            _currentCulture = locale.Identifier.CultureInfo;
#endif
        }

        private static void WarnIgnoredOptions(LocalizationOptions options, string reason)
        {
            if (options != null && !ReferenceEquals(options, _options))
            {
                Log.Warning($"{LogTag} {reason} 새로 넘긴 옵션은 무시합니다.", LogColor.Yellow);
            }
        }

        #endregion

        #region Private Helpers - Locales

        private static void CollectAvailableLocales()
        {
            _locales.Clear();
            _availableCodes.Clear();

            ILocalesProvider provider = LocalizationSettings.AvailableLocales;
            List<Locale> locales = provider != null ? provider.Locales : null;
            if (locales == null)
            {
                return;
            }

            for (int i = 0; i < locales.Count; i++)
            {
                Locale locale = locales[i];
                if (locale == null)
                {
                    continue;
                }

                string code = locale.Identifier.Code;
                if (string.IsNullOrEmpty(code))
                {
                    continue;
                }

                _locales.Add(locale);
                _availableCodes.Add(code);
            }
        }

        //== 저장된 선택 → 기기 언어 → 대체 언어 → 첫 번째 Locale 순서입니다.
        private static int DecideInitialLocaleIndex()
        {
            string chosen = null;
            if (_options.SaveSelection)
            {
                string saved = PlayerPrefs.GetString(GetSelectionKey(), string.Empty);
                if (!string.IsNullOrEmpty(saved))
                {
                    chosen = LanguageMatcher.FindBest(saved, _availableCodes);
                }
            }

            if (chosen == null)
            {
                chosen = MatchSystemLanguage();
            }

            if (chosen == null)
            {
                chosen = LanguageMatcher.FindBest(_options.FallbackCode, _availableCodes);
            }

            int index = chosen != null ? _availableCodes.IndexOf(chosen) : -1;
            return index >= 0 ? index : 0;
        }

        private static int FindLocaleIndex(string code)
        {
            string best = LanguageMatcher.FindBest(code, _availableCodes);
            return best != null ? _availableCodes.IndexOf(best) : -1;
        }

        //== 미리 캐싱 모드에서 대체 언어 테이블을 고를 때도 씁니다. 사용할 수 없으면 null 입니다.
        private static Locale FindFallbackLocale()
        {
            string code = LanguageMatcher.FindBest(_options.FallbackCode, _availableCodes);
            if (code == null)
            {
                return null;
            }

            int index = _availableCodes.IndexOf(code);
            return index >= 0 ? _locales[index] : null;
        }

        private static string GetSelectionKey()
        {
            string key = _options != null ? _options.SelectionKey : null;
            return string.IsNullOrEmpty(key) ? LocalizationOptions.DefaultSelectionKey : key;
        }

        #endregion

        #region Private Helpers - Async

        //== Addressables 핸들이 끝날 때까지 프레임마다 PercentComplete 를 진행률 [from, to] 에 옮겨 보고합니다.
        //== 실패하면 OperationException 을 경고로 남기고 false 입니다. 세대가 바뀌면 아무것도 보고하지 않고 false 입니다.
        //== 핸들은 해제하지 않습니다. 소유자(호출자 또는 StringDatabase)가 관리합니다.
        private static async BoolTask WaitHandleAsync(AsyncOperationHandle handle, LocalizationStage stage, float from, float to, string detail, int epoch)
        {
            if (!handle.IsValid())
            {
                Log.Warning($"{LogTag} 유효하지 않은 핸들입니다: {stage} {detail}", LogColor.Yellow);
                return false;
            }

            while (!handle.IsDone)
            {
                ReportProgress(stage, Mathf.Lerp(from, to, handle.PercentComplete), detail);
                await NextFrame();
                if (epoch != _epoch)
                {
                    return false;
                }

                //== 기다리는 사이 다른 코드가 핸들을 해제하면 IsDone 을 읽을 수 없습니다.
                if (!handle.IsValid())
                {
                    Log.Warning($"{LogTag} 기다리는 중에 핸들이 해제됐습니다: {stage} {detail}", LogColor.Yellow);
                    return false;
                }
            }

            if (handle.Status != AsyncOperationStatus.Succeeded)
            {
                Log.Warning($"{LogTag} 비동기 작업 실패({stage} {detail}): {handle.OperationException}", LogColor.Yellow);
                return false;
            }

            ReportProgress(stage, to, detail);
            return true;
        }

        //== 다음 프레임까지 기다리는 awaitable 을 그대로 돌려줍니다. 매 프레임 기다리는 루프마다 async 상태 기계를 하나 더 만들지 않기 위해서입니다.
        //== UniTask 가 있으면 PlayerLoop 의 다음 Update, 없으면 UnitySynchronizationContext 를 거쳐 다음 프레임에 이어집니다.
        private static FrameAwaitable NextFrame()
        {
#if COCOALIB_UNITASK
            return Cysharp.Threading.Tasks.UniTask.Yield();
#else
            return System.Threading.Tasks.Task.Yield();
#endif
        }

        #endregion

        #region Internal API - Targets

        /// <summary>UI 컴포넌트를 언어 알림 대상에 넣습니다. 이미 들어 있으면 아무것도 하지 않습니다. O(1).</summary>
        /// <remarks>
        /// 대상이 기억한 번호가 실제로 그 자리를 가리킬 때만 이미 등록된 것으로 봅니다.
        /// 도메인 리로드를 끈 에디터에서 목록이 비워졌거나 번호가 어긋난 대상이 영영 등록되지 않는 일을 막기 위해서입니다.
        /// </remarks>
        internal static void RegisterTarget(ILocalizedTarget target)
        {
            if (target == null)
            {
                return;
            }

            int index = target.TargetIndex;
            if (index >= 0 && index < _targets.Count && ReferenceEquals(_targets[index], target))
            {
                return;
            }

            target.TargetIndex = _targets.Count;
            _targets.Add(target);
        }

        /// <summary>
        /// 알림 대상에서 뺍니다. 마지막 대상을 빈 자리로 옮기고(swap-remove) 그 대상의 번호를 고쳐, 목록 중간을 당기지 않습니다. O(1).
        /// </summary>
        internal static void UnregisterTarget(ILocalizedTarget target)
        {
            if (target == null)
            {
                return;
            }

            int index = target.TargetIndex;
            target.TargetIndex = -1;
            if (index < 0 || index >= _targets.Count || !ReferenceEquals(_targets[index], target))
            {
                return;
            }

            int last = _targets.Count - 1;
            if (index != last)
            {
                ILocalizedTarget moved = _targets[last];
                _targets[index] = moved;
                moved.TargetIndex = index;
            }

            _targets.RemoveAt(last);
        }

        #endregion

        #region Private Helpers - Progress & Events

        //== 등록된 UI 컴포넌트에 언어 적용을 알립니다. 대상이 알림 안에서 다른 대상을 켜고 끌 수 있으므로 버퍼에 복사한 뒤 돕니다.
        //== 대상 하나의 예외가 나머지를 막지 않게 따로 잡습니다. 다 돈 뒤 버퍼를 비워 파괴된 컴포넌트를 붙잡지 않습니다.
        private static void NotifyTargets(bool initialized)
        {
            int count = _targets.Count;
            if (count == 0)
            {
                return;
            }

            if (_targetBuffer.Length < count)
            {
                _targetBuffer = new ILocalizedTarget[Math.Max(count, _targetBuffer.Length * 2)];
            }

            _targets.CopyTo(_targetBuffer);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    _targetBuffer[i].OnLanguageApplied(initialized);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} 현지화 컴포넌트 갱신 중 예외 발생: {e}", LogColor.Red);
                }
            }

            Array.Clear(_targetBuffer, 0, count);
        }


        private static void BeginOperation(IProgress<LocalizationProgress> progress)
        {
            _progressTargets.Clear();
            if (progress != null)
            {
                _progressTargets.Add(progress);
            }

            _progress = new LocalizationProgress(LocalizationStage.None, 0f, null);
        }

        private static void EndOperation()
        {
            _progressTargets.Clear();
        }

        //== 한 작업 안에서 Value 가 줄지 않게 막습니다. 준비기가 진행률을 되돌려 보고해도 로딩 막대가 뒤로 가지 않습니다.
        //== 직전 보고와 단계, 값, 대상이 모두 같으면 보내지 않습니다. 핸들을 기다리는 루프가 매 프레임 같은 값을 보내 구독자가 UI 를 헛되이 갱신하지 않게 합니다.
        private static void ReportProgress(LocalizationStage stage, float value, string detail)
        {
            if (value < _progress.Value)
            {
                value = _progress.Value;
            }

            if (value > 1f)
            {
                value = 1f;
            }

            if (stage == _progress.Stage && value == _progress.Value && string.Equals(detail ?? string.Empty, _progress.Detail, StringComparison.Ordinal))
            {
                return;
            }

            _progress = new LocalizationProgress(stage, value, detail);
            for (int i = 0; i < _progressTargets.Count; i++)
            {
                SafeReport(_progressTargets[i], _progress);
            }
        }

        private static void SafeReport(IProgress<LocalizationProgress> target, LocalizationProgress value)
        {
            try
            {
                target.Report(value);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 진행률 구독자에서 예외 발생: {e}", LogColor.Red);
            }
        }

        //== 구독자 하나의 예외가 나머지를 막지 않도록 개별로 호출합니다.
        //== GetInvocationList 는 배열을 만들지만 언어 이벤트는 세션당 몇 번 수준이라 문제되지 않습니다.
        private static void RaiseLanguageEvent(Action<string> handlers, string code, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<string>)list[i]).Invoke(code);
                }
                catch (Exception e)
                {
                    Log.Error($"{LogTag} {eventName} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Domain Reload

#if UNITY_EDITOR
        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 언어 상태, 구독, 준비기가 남지 않게 합니다.
        //== 세대 번호를 올려, 아직 기다리던 이전 플레이의 비동기 흐름이 깨어나도 새 플레이의 상태를 건드리지 않고 끝나게 합니다.
        //== 이전 플레이의 Addressables 핸들은 무효일 수 있으므로 Release 하지 않고 참조만 버립니다(ResetModeState).
        //== 플레이어 빌드에서는 정적 상태가 처음부터 비어 있고, 같은 시점에 등록한 준비기를 지우지 않도록 에디터에서만 돌립니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _preparers.Clear();
            _locales.Clear();
            _availableCodes.Clear();
            _progressTargets.Clear();
            _options = null;
            _initSource = null;
            _isInitializing = false;
            _isReady = false;
            _currentLocale = null;
            _currentCode = null;
            _progress = default;
            _latestRequestId = 0;
            _isSwitching = false;
            _waitingRequests = 0;
            _epoch++;
            _targets.Clear();
            LanguageInitialized = null;
            LanguageChanged = null;
            BeforeTargetsNotified = null;
            ResetModeState();
        }
#endif

        #endregion
    }
}
