using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 데스크톱 펫 창의 진입점. 투명 창, 클릭 통과, 끌기, 위치 기억, 트레이, 자동 실행을 한곳에서 관리합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 씬에 하나 둡니다(메뉴 GameObject/Cocoa/Lib/Desktop Pet Setup 이 만들어 줍니다). 두 번째 인스턴스는 경고를 남기고 스스로 꺼집니다.
    /// 씬을 바꿔도 유지하려면 Persist Across Scenes 를 켜세요. 기본으로 끈 이유: 무조건 DontDestroyOnLoad 하면 이 컴포넌트가 있는 씬을 다시 불러올 때마다 사본이 생기고,
    /// 씬마다 다른 설정(예: 타이틀은 캐릭터 창, 본 화면은 Overlay)을 쓸 수도 없습니다(wpc 에서 겪은 문제).
    /// </para>
    /// <para>
    /// Windows 플레이어(에디터 제외)에서만 실제 창을 다룹니다. 에디터에서는 에디터 창을 절대 건드리지 않고, 게임 뷰를 창으로 보는 모의 모드로 돌아
    /// 클릭 통과 판정을 게임 뷰 위 오버레이로 보여 주고 끌기, 가장자리 붙이기, 위치 기억을 시험할 수 있게 합니다.
    /// </para>
    /// <para>
    /// 실행 중 설정은 Settings 로 읽고 Set 메서드로 바꿉니다. 바꾸면 창에 바로 적용되고 저장되며 SettingsChanged 가 발생합니다.
    /// 필요한 Player Settings 는 "Cocoa/Lib/Desktop/프로젝트 설정 점검" 메뉴가 확인하고 고쳐 줍니다.
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Desktop/Desktop Window")]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-1000)]
    public sealed partial class DesktopWindow : MonoBehaviour
    {
        #region Constants

        //== 디스플레이 변경 메시지를 놓친 경우를 대비해 모니터 배치를 다시 확인하는 간격(초).
        private const float MonitorPollInterval = 2f;

        #endregion

        #region Serialized Fields

        [SerializeField]
        [Tooltip("기본 설정. 저장된 설정이 있으면 실행 때 그것으로 덮어씁니다.")]
        private DesktopWindowSettings _settings = new DesktopWindowSettings();

        [SerializeField]
        [Tooltip("설정과 위치를 PlayerPrefs(접두사 Cocoa.Lib.Desktop.)에 저장하고 다음 실행 때 불러옵니다.")]
        private bool _persistSettings = true;

        [SerializeField]
        [Tooltip("에디터 플레이에서도 저장본을 불러오고 저장합니다. 끄면 에디터에서는 항상 인스펙터 값으로 시작해, 인스펙터를 고친 결과를 바로 볼 수 있습니다.")]
        private bool _persistInEditor;

        [SerializeField]
        [Tooltip("저장 키. 한 PC 에서 여러 펫 앱을 만들면 Player Settings 의 회사·제품 이름으로 이미 나뉘므로 보통 그대로 둡니다.")]
        private string _saveKey = DesktopSettingsStore.DefaultKey;

        [SerializeField]
        [Tooltip("CharacterWindow 모드의 창 크기(물리 픽셀).")]
        private Vector2Int _characterWindowSize = new Vector2Int(256, 256);

        [SerializeField]
        [Tooltip("DWM 투명 처리 방식. 기본(BlurBehind)이 맞지 않는 환경에서만 바꾸세요.")]
        private DesktopTransparencyMethod _transparencyMethod = DesktopTransparencyMethod.BlurBehind;

        [SerializeField]
        [Min(1)]
        [Tooltip("시작 후 몇 프레임 뒤에 창을 처음 바꿀지. 유니티가 창을 만들고 스왑체인을 준비하기 전에 바꾸면 첫 프레임 뒤에 스타일이 되돌려지는 경우가 있습니다.")]
        private int _firstApplyDelayFrames = 3;

        [SerializeField]
        [Tooltip("Overlay 창 높이를 1 픽셀 줄입니다. 모니터를 꽉 채운 창은 Windows 셸이 전체 화면 앱으로 보아 작업 표시줄을 뒤로 보내거나 알림을 막을 수 있습니다.")]
        private bool _overlayAvoidFullscreenDetection = true;

        [SerializeField]
        [Tooltip("좌표 변환과 끌기에 쓰는 카메라. 비우면 Camera.main.")]
        private Camera _camera;

        [SerializeField]
        [Tooltip("씬을 바꿔도 유지합니다. 켜면 이 오브젝트는 씬 최상위에 있어야 합니다.")]
        private bool _persistAcrossScenes;

        [SerializeField]
        [Tooltip("커서 아래 픽셀 알파로 판정하는 기본 히트 테스터(PixelAlphaHitTester)를 이 오브젝트에 붙입니다.")]
        private bool _addPixelHitTester = true;

        [SerializeField]
        [Min(0.02f)]
        [Tooltip("커서가 멈춰 있어도 클릭 통과를 다시 판정하는 간격(초). 캐릭터가 움직이거나 모양이 바뀌는 것을 따라갑니다.")]
        private float _idleRecheckInterval = 0.15f;

        [SerializeField]
        [Min(0f)]
        [Tooltip("판정 사이 최소 간격(초). 0 이면 커서가 움직인 프레임마다 판정합니다.")]
        private float _minEvaluateInterval;

        [SerializeField]
        [Min(0f)]
        [Tooltip("Overlay 모드의 판정 최소 간격(초). 픽셀 테스터는 판정마다 화면 전체(모니터 크기)를 GPU 에서 복사하므로 커서가 움직이는 매 프레임 복사하지 않게 늘려 둡니다. 둘 중 큰 값을 씁니다.")]
        private float _overlayMinEvaluateInterval = 0.05f;

        [SerializeField]
        [Tooltip("Overlay 모드에서 끌 대상. 비우면 DesktopDragHandle 이 자기 Transform 을 넘깁니다.")]
        private Transform _overlayDragTarget;

        [SerializeField]
        [Tooltip("CharacterWindow 모드에서 가장자리 붙이기와 화면 안 제한에 쓸 내용 경계. 지정하면 창 전체가 아니라 이 Transform(자식 포함) 렌더러 경계가 화면 끝·작업 표시줄에 붙습니다. 비우면 창 사각형을 씁니다.")]
        private Transform _contentBounds;

        [SerializeField]
        [Min(0)]
        [Tooltip("배율 100% 에서 가장자리에 붙는 거리(픽셀). 모니터 배율에 맞춰 늘어납니다. 0 이면 기본값 10.")]
        private int _snapDistance = DesktopPlacement.DefaultSnapDistance;

        [SerializeField]
        [Tooltip("트레이 아이콘을 띄웁니다. 작업 표시줄에서 숨기려면 켜야 합니다.")]
        private bool _showTrayIcon = true;

        [SerializeField]
        [Tooltip("트레이 아이콘에 마우스를 올렸을 때 문구. 비우면 제품 이름.")]
        private string _trayTooltip = string.Empty;

        [SerializeField]
        [Tooltip("트레이 아이콘 파일(.ico). StreamingAssets 기준 상대 경로 또는 절대 경로. 비우면 실행 파일 아이콘.")]
        private string _trayIconPath = string.Empty;

        [SerializeField]
        [Tooltip("내장 항목(항상 위, 작업 표시줄, 클릭 통과, 불투명도, 위치 초기화, 자동 실행, 종료)을 메뉴에 넣습니다.")]
        private bool _showBuiltInTrayItems = true;

        [SerializeField]
        [Tooltip("내장 항목 문구. 비운 항목은 빠집니다.")]
        private DesktopTrayLabels _trayLabels = new DesktopTrayLabels();

        [SerializeField]
        [Tooltip("트레이 아이콘을 왼쪽 클릭하면 창을 앞으로 가져옵니다.")]
        private bool _focusOnTrayClick = true;

        [SerializeField]
        [Tooltip("자동 실행 레지스트리 값 이름. 비우면 제품 이름.")]
        private string _startupValueName = string.Empty;

        [SerializeField]
        [Tooltip("자동 실행 때 붙일 인자. 예: --startup")]
        private string _startupArguments = string.Empty;

        [SerializeField]
        [Tooltip("에디터 게임 뷰에 클릭 통과 판정과 모의 창 상태를 겹쳐 보여 줍니다.")]
        private bool _showEditorOverlay = true;

        #endregion

        #region Static Fields

        private static DesktopWindow _current;

        #endregion

        #region Fields

        private IDesktopWindowHost _host;
        private DesktopSettingsStore _store;
        private DesktopWindowSettings _runtime;
        private readonly DesktopClickThrough _clickThrough = new DesktopClickThrough();
        private readonly List<DesktopMonitor> _monitors = new List<DesktopMonitor>();
        private string _layoutKey = string.Empty;

        private bool _isInitialized;
        private bool _isApplied;
        private bool _isShuttingDown;
        private bool _reapplyRequested;
        private int _seenDisplayChangeCount;
        private float _nextMonitorPoll;
        private Coroutine _layoutRoutine;
        private bool _warnedHiddenWithoutTray;
        private bool _trayIconFailed;
        private bool _messageThreadPending;
        private float _nextMessageThreadRetry;
        private Transform _lastDraggedOverlayTarget;

        #endregion

        #region Events

        /// <summary>설정이 바뀌었을 때. 인자는 현재 설정(읽기 전용으로 쓰세요)입니다.</summary>
        public event Action<DesktopWindowSettings> SettingsChanged;

        /// <summary>클릭 통과 상태가 바뀌었을 때. 인자가 true 면 클릭 통과 중입니다.</summary>
        public event Action<bool> ClickThroughChanged;

        /// <summary>모니터 배치가 바뀌었을 때(모니터 연결·해제, 해상도·배율 변경, 작업 표시줄 이동).</summary>
        public event Action DisplayChanged;

        #endregion

        #region Properties

        /// <summary>활성 인스턴스. 없으면 null.</summary>
        public static DesktopWindow Current
        {
            get { return _current; }
        }

        /// <summary>
        /// 현재 설정. 직접 고치지 말고 Set 메서드를 쓰세요. 직접 고쳤다면 ApplySettings(Settings) 로 반영합니다.
        /// </summary>
        /// <remarks>
        /// Awake 전(초기화 전)에는 인스펙터 기본값을 돌려줍니다. 이때 Set 메서드는 경고만 남기고 아무 것도 하지 않습니다.
        /// 초기화 전에 바꾼 값이 인스펙터 기본값(직렬화된 값)을 고치거나, Awake 에서 저장본으로 덮여 사라지는 것을 막기 위해서입니다.
        /// </remarks>
        public DesktopWindowSettings Settings
        {
            get { return _runtime ?? _settings; }
        }

        /// <summary>실제 운영체제 창을 다루는지. 에디터와 Windows 가 아닌 플랫폼에서는 false 입니다.</summary>
        public bool IsNative
        {
            get { return _host != null && _host.IsNative; }
        }

        /// <summary>지금 클릭 통과 중인지.</summary>
        public bool IsClickThrough
        {
            get { return !_clickThrough.IsSolid; }
        }

        /// <summary>커서 아래에 클릭을 받을 내용이 있어 창이 클릭을 받는 상태인지. IsClickThrough 의 반대입니다.</summary>
        public bool IsSolid
        {
            get { return _clickThrough.IsSolid; }
        }

        /// <summary>좌표 변환에 쓰는 카메라.</summary>
        public Camera TargetCamera
        {
            get { return _camera != null ? _camera : Camera.main; }
            set { _camera = value; }
        }

        /// <summary>
        /// Overlay 모드에서 끌 기본 대상. Overlay 위치 기억과 복원, 위치 초기화도 이 대상에 적용합니다.
        /// 비어 있으면 마지막으로 끈 대상, 그것도 없으면 씬의 첫 DesktopDragHandle 대상을 씁니다(RememberedOverlayTarget).
        /// </summary>
        public Transform OverlayDragTarget
        {
            get { return _overlayDragTarget; }
            set { _overlayDragTarget = value; }
        }

        /// <summary>
        /// Overlay 위치를 기억하고 복원하는 대상. Overlay Drag Target, 없으면 마지막으로 끈 대상, 그것도 없으면 씬의 첫 DesktopDragHandle 의 대상입니다.
        /// </summary>
        /// <remarks>
        /// 위치 기록은 대상 하나만 남깁니다. 캐릭터 여러 개를 띄우는 앱은 각자 위치를 직접 저장하세요.
        /// 시작할 때는 아직 끈 대상이 없으므로, 확실히 복원하려면 Overlay Drag Target 을 지정하세요.
        /// </remarks>
        public Transform RememberedOverlayTarget
        {
            get
            {
                if (_overlayDragTarget != null)
                {
                    return _overlayDragTarget;
                }

                if (_lastDraggedOverlayTarget != null)
                {
                    return _lastDraggedOverlayTarget;
                }

                DesktopDragHandle handle = FindFirstObjectByType<DesktopDragHandle>();
                return handle != null ? handle.Target : null;
            }
        }

        /// <summary>CharacterWindow 모드의 내용 경계(가장자리 붙이기 기준). 비우면 창 사각형을 씁니다.</summary>
        public Transform ContentBounds
        {
            get { return _contentBounds; }
            set { _contentBounds = value; }
        }

        /// <summary>현재 모니터 배치 키.</summary>
        public string LayoutKey
        {
            get { return _layoutKey; }
        }

        /// <summary>CharacterWindow 모드의 창 크기. 바꾸면 바로 적용됩니다.</summary>
        public Vector2Int CharacterWindowSize
        {
            get { return _characterWindowSize; }
            set
            {
                Vector2Int size = new Vector2Int(Mathf.Max(16, value.x), Mathf.Max(16, value.y));
                if (size == _characterWindowSize)
                {
                    return;
                }

                _characterWindowSize = size;
                if (_isApplied && Settings.mode == DesktopWindowMode.CharacterWindow)
                {
                    ApplyLayout(false);
                }
            }
        }

        /// <summary>에디터 게임 뷰 오버레이를 그릴지. 빌드에서는 영향이 없습니다.</summary>
        public bool ShowEditorOverlay
        {
            get { return _showEditorOverlay; }
            set { _showEditorOverlay = value; }
        }

        internal IDesktopWindowHost Host
        {
            get { return _host; }
        }

        internal IReadOnlyList<DesktopMonitor> MonitorList
        {
            get { return _monitors; }
        }

        internal DesktopHitResult LastHitResult
        {
            get { return _clickThrough.LastResult; }
        }

        internal Vector2 LastHitScreenPoint
        {
            get { return _clickThrough.LastScreenPoint; }
        }

        #endregion

        #region Unity Messages

        private void Awake()
        {
            if (_current != null && _current != this)
            {
                Log.Warning($"[DesktopWindow] 이미 활성 인스턴스({_current.name})가 있어 '{name}' 를 끕니다. 씬마다 하나만 두거나 Persist Across Scenes 를 쓰세요.", LogColor.Yellow);
                enabled = false;
                return;
            }

            _current = this;
            if (_persistAcrossScenes)
            {
                if (transform.parent != null)
                {
                    Log.Warning("[DesktopWindow] Persist Across Scenes 는 최상위 오브젝트에서만 동작합니다. 부모에서 떼어 냅니다.", LogColor.Yellow);
                    transform.SetParent(null, true);
                }

                DontDestroyOnLoad(gameObject);
            }

            Initialize();
        }

        private void Start()
        {
            if (_current == this && _isInitialized)
            {
                StartCoroutine(FirstApplyRoutine());
            }
        }

        //== 다시 켜지면 바로 판정합니다.
        private void OnEnable()
        {
            if (_current == this && _isInitialized)
            {
                _clickThrough.Invalidate();
            }
        }

        //== 꺼진 동안은 판정이 돌지 않으므로, 클릭 통과 상태로 굳어 펫을 누를 수 없게 되지 않도록 끌기를 끝내고 클릭을 받는 상태로 둡니다.
        private void OnDisable()
        {
            if (_current == this && _isInitialized && !_isShuttingDown)
            {
                EndDrag();
                if (_clickThrough.ForceSolid())
                {
                    NotifyClickThroughChanged();
                }

                if (_isApplied)
                {
                    _host.SetClickThrough(false);
                }
            }

            OnDisableEditorOverlay();
        }

        partial void OnDisableEditorOverlay();

        private void Update()
        {
            if (_current != this || !_isInitialized)
            {
                return;
            }

            float now = Time.unscaledTime;
            RetryMessageThread(now);

            if (!_isApplied)
            {
                return;
            }

            if (_host.Poll(now))
            {
                _reapplyRequested = true;
            }

            PollDisplayChange(now);

            if (_reapplyRequested)
            {
                _reapplyRequested = false;
                ApplyStyle(true);
            }

            TickDrag();
            TickClickThrough(now);
        }

        //== 포커스를 다시 얻거나 일시 정지에서 돌아올 때 DWM 이 창을 다시 합성해 투명이 풀리는 경우가 있어 다시 적용합니다.
        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus && _isApplied)
            {
                _reapplyRequested = true;
                _clickThrough.Invalidate();
            }
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused && _isApplied)
            {
                _reapplyRequested = true;
                _clickThrough.Invalidate();
            }
        }

        private void OnApplicationQuit()
        {
            SaveNow();
        }

        private void OnDestroy()
        {
            if (_current != this)
            {
                return;
            }

            Shutdown();
            _current = null;
        }

        private void OnValidate()
        {
            _characterWindowSize = new Vector2Int(Mathf.Max(16, _characterWindowSize.x), Mathf.Max(16, _characterWindowSize.y));
            _settings?.Sanitize();
        }

        #endregion

        #region Public Methods - Window

        /// <summary>투명, 테두리, 맨 위, 불투명도를 다음 프레임에 강제로 다시 적용합니다. 다른 코드가 창 스타일을 건드린 뒤 부르세요.</summary>
        public void ForceReapply()
        {
            _reapplyRequested = true;
            _clickThrough.Invalidate();
        }

        /// <summary>창 사각형(데스크톱 픽셀). 얻지 못하면 false.</summary>
        public bool TryGetWindowRect(out RectInt rect)
        {
            if (_host == null)
            {
                rect = default;
                return false;
            }

            return _host.TryGetWindowRect(out rect);
        }

        /// <summary>
        /// CharacterWindow 모드에서 창을 데스크톱 좌표로 옮깁니다. 가상 데스크톱 밖으로 나가지 않게 밀어 넣습니다. Overlay 모드에서는 아무 것도 하지 않습니다.
        /// </summary>
        public void MoveWindowTo(Vector2Int position)
        {
            if (_host == null || Settings.mode != DesktopWindowMode.CharacterWindow || !_host.TryGetWindowRect(out RectInt rect))
            {
                return;
            }

            RectInt target = DesktopPlacement.ClampInside(new RectInt(position, rect.size), DesktopPlacement.GetVirtualBounds(_monitors));
            _host.SetWindowRect(target, false);
            RecordPlacement();
        }

        /// <summary>창을 앞으로 가져옵니다.</summary>
        public void Focus()
        {
            _host?.Focus();
        }

        /// <summary>앱을 끝냅니다. 에디터에서는 플레이 모드를 멈춥니다.</summary>
        public void Quit()
        {
            SaveNow();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        #endregion

        #region Private Methods - Lifecycle

        private void Initialize()
        {
            _runtime = _settings.Clone();
            _runtime.Sanitize();
            bool persist = _persistSettings && (_persistInEditor || !Application.isEditor);
            bool loaded = false;
            bool firstRun = false;
            if (persist)
            {
                _store = new DesktopSettingsStore(null, _saveKey);
                firstRun = !_store.Exists;
                loaded = _store.TryLoadInto(_runtime);
            }

            _host = DesktopWindowHost.Create();
            if (_host.IsNative)
            {
                //== 펫은 대부분 포커스 없이 돕니다. Player Settings 를 깜빡해도 멈추지 않게 wpc 처럼 실행 중에 강제로 켭니다.
                Application.runInBackground = true;
            }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            //== 창 핸들을 먼저 찾아 두어야 메시지 스레드가 트레이 아이콘(실행 파일 아이콘)과 맨 위 유지 대상을 압니다.
            if (!_host.IsValid)
            {
                Log.Warning("[DesktopWindow] 유니티 창을 아직 찾지 못했습니다. 다음 프레임부터 다시 찾습니다.", LogColor.Yellow);
            }

            if (!DesktopMessageThread.Start())
            {
                ScheduleMessageThreadRetry(Time.unscaledTime);
            }
#endif

            if (_addPixelHitTester && GetComponent<PixelAlphaHitTester>() == null)
            {
                gameObject.AddComponent<PixelAlphaHitTester>();
            }

            _clickThrough.IdleRecheckInterval = _idleRecheckInterval;

            RefreshMonitors();
            _seenDisplayChangeCount = _host.DisplayChangeCount;

            InitializeStartup(loaded, firstRun);

            InitializeTray();
            _isInitialized = true;
        }

        private IEnumerator FirstApplyRoutine()
        {
            //== 유니티가 창과 스왑체인을 준비하고 첫 화면을 그린 뒤에 바꿉니다. 너무 이르면 유니티가 창 스타일을 다시 씁니다.
            for (int i = 0; i < _firstApplyDelayFrames; i++)
            {
                yield return null;
            }

            yield return new WaitForEndOfFrame();

            _isApplied = true;
            ApplyStyle(true);
            ApplyLayout(true);
            _host.SetClickThrough(IsClickThrough);
            _clickThrough.Invalidate();
        }

        private void Shutdown()
        {
            if (_isShuttingDown)
            {
                return;
            }

            _isShuttingDown = true;
            EndDrag();
            SaveNow();

            //== 직접 만든 SaveManager 는 저장 뒤 정리합니다(AppLifecycle 구독 해제).
            _store?.Dispose();
            _store = null;
            ShutdownTray();

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            DesktopMessageThread.Stop();
#endif

            _host?.Dispose();
        }

        #endregion

        #region Private Methods - Style

        private void ApplyStyle(bool force)
        {
            if (!_isApplied || _host == null)
            {
                return;
            }

            DesktopWindowSettings settings = Settings;
            _host.ApplyStyle(new DesktopWindowStyle
            {
                AlwaysOnTop = settings.alwaysOnTop,
                HideFromTaskbar = IsHiddenFromTaskbarEffective(),
                Opacity = settings.opacity,
                TransparencyMethod = _transparencyMethod,
            }, force);

            //== 핸들을 다시 찾았거나 스타일을 다시 쓴 뒤에도 운영체제 쪽 클릭 통과 비트가 내부 상태와 같게 맞춥니다.
            _host.SetClickThrough(IsClickThrough);
        }

        //== 메시지 스레드를 시작하지 못하면(이전 스레드 정리 중) 트레이가 없는 것으로 보고 작업 표시줄 숨김을 풀고, 2 초마다 다시 시도합니다.
        private void ScheduleMessageThreadRetry(float now)
        {
            _messageThreadPending = true;
            _nextMessageThreadRetry = now + 2f;
            DesktopTray.ReportIconFailed(true);
        }

        private void RetryMessageThread(float now)
        {
            if (!_messageThreadPending || now < _nextMessageThreadRetry)
            {
                return;
            }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!DesktopMessageThread.Start())
            {
                _nextMessageThreadRetry = now + 2f;
                return;
            }

            //== 새 스레드는 시작할 때 저장된 트레이·맨 위 상태로 아이콘을 등록합니다. 등록이 다시 실패하면 스레드가 다시 알립니다.
            _messageThreadPending = false;
            DesktopTray.ReportIconFailed(false);
            ApplyStyle(true);
#endif
        }

        //== 자동 실행 규칙:
        //== 1) 저장본을 읽었으면 저장된 설정대로 레지스트리를 맞춥니다.
        //== 2) 저장을 켰는데 저장본이 전혀 없는 진짜 첫 실행이면, 인스펙터 기본값이 "켬" 일 때만 등록합니다. "끔" 이면 레지스트리를 따릅니다(설치 프로그램이 등록한 값을 지우지 않기 위해).
        //== 3) 저장을 껐거나 저장본이 손상됐으면 레지스트리를 지우지 않고 그 상태를 설정으로 읽어 옵니다.
        private void InitializeStartup(bool settingsLoaded, bool firstRun)
        {
            DesktopStartup.ValueName = _startupValueName;
            DesktopStartup.Arguments = _startupArguments;
            if (!DesktopStartup.IsSupported)
            {
                return;
            }

            string valueName = DesktopStartup.ValueName;
            if (settingsLoaded)
            {
                //== 제품 이름(값 이름)이 바뀌었으면 예전 이름으로 남은 값을 지웁니다.
                string previousName = _runtime.startupValueName;
                if (!string.IsNullOrEmpty(previousName) && previousName != valueName && !DesktopStartup.RemoveValue(previousName))
                {
                    Log.Warning($"[DesktopWindow] 예전 자동 실행 값 '{previousName}' 을 지우지 못했습니다.", LogColor.Yellow);
                }

                if (!DesktopStartup.Reapply(_runtime.launchOnStartup))
                {
                    Log.Warning("[DesktopWindow] 자동 실행 설정을 레지스트리에 맞추지 못했습니다. 레지스트리 상태를 따릅니다.", LogColor.Yellow);
                    _runtime.launchOnStartup = DesktopStartup.IsEnabled;
                }
            }
            else if (firstRun && _runtime.launchOnStartup)
            {
                if (!DesktopStartup.Reapply(true))
                {
                    Log.Warning("[DesktopWindow] 첫 실행 자동 실행 등록에 실패했습니다.", LogColor.Yellow);
                    _runtime.launchOnStartup = DesktopStartup.IsEnabled;
                }
            }
            else
            {
                _runtime.launchOnStartup = DesktopStartup.IsEnabled;

                //== 등록돼 있으면 경로만 지금 실행 파일로 고칩니다(앱을 옮긴 경우). 지우지는 않습니다.
                if (_runtime.launchOnStartup)
                {
                    DesktopStartup.Reapply(true);
                }
            }

            _runtime.startupValueName = valueName;
        }

        //== 트레이 아이콘이 없으면 작업 표시줄에서 숨긴 창으로 돌아올 방법(Alt+Tab 포함)이 없어 숨기지 않습니다.
        private bool IsHiddenFromTaskbarEffective()
        {
            if (!Settings.hideFromTaskbar)
            {
                return false;
            }

            if (_showTrayIcon && !_trayIconFailed)
            {
                return true;
            }

            if (!_warnedHiddenWithoutTray)
            {
                _warnedHiddenWithoutTray = true;
                Log.Warning("[DesktopWindow] 트레이 아이콘이 없어(꺼짐 또는 등록 실패) 작업 표시줄 숨김을 적용하지 않습니다.", LogColor.Yellow);
            }

            return false;
        }

        #endregion

        #region Private Methods - Click Through

        private void TickClickThrough(float now)
        {
            _clickThrough.MinInterval = Settings.mode == DesktopWindowMode.Overlay ? Mathf.Max(_minEvaluateInterval, _overlayMinEvaluateInterval) : _minEvaluateInterval;

            bool suspended = IsDragging || AppLifecycle.IsPaused || _host.IsMinimized;
            if (!_clickThrough.Evaluate(_host, now, Settings.clickThrough, suspended))
            {
                return;
            }

            _host.SetClickThrough(IsClickThrough);
            NotifyClickThroughChanged();
        }

        private void NotifyClickThroughChanged()
        {
            bool clickThrough = IsClickThrough;
            try
            {
                ClickThroughChanged?.Invoke(clickThrough);
            }
            catch (Exception exception)
            {
                Log.Error($"[DesktopWindow] ClickThroughChanged 처리 중 예외.\n{exception}");
            }
        }

        #endregion

        #region Private Methods - Monitors

        private void PollDisplayChange(float now)
        {
            int count = _host.DisplayChangeCount;
            if (count == _seenDisplayChangeCount && now < _nextMonitorPoll)
            {
                return;
            }

            _seenDisplayChangeCount = count;
            _nextMonitorPoll = now + MonitorPollInterval;

            string previous = _layoutKey;
            RefreshMonitors();
            if (previous == _layoutKey)
            {
                return;
            }

            //== 배치가 바뀌면 새 배치에서 기억한 위치로 옮기고(없으면 보이는 곳으로 밀어 넣고), Overlay 는 덮을 영역을 다시 계산합니다.
            ApplyLayout(true);
            ForceReapply();

            try
            {
                DisplayChanged?.Invoke();
            }
            catch (Exception exception)
            {
                Log.Error($"[DesktopWindow] DisplayChanged 처리 중 예외.\n{exception}");
            }
        }

        private void RefreshMonitors()
        {
            _host.GetMonitors(_monitors);
            _layoutKey = DesktopPlacement.BuildLayoutKey(_monitors);
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 인스턴스가 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _current = null;
        }

        #endregion
    }
}
