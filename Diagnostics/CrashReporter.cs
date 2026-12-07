using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 직전 실행이 비정상 종료됐는지 알아내고, 그 실행의 로그를 보고서로 보냅니다. 첫 씬의 루트 오브젝트에 붙여 두면 됩니다.
    /// </summary>
    /// <remarks>
    /// 실행 중 표시(running flag)를 씁니다. 시작하면 1, 정상 종료하면 0 이고, 모바일에서 앱을 내리면 0, 다시 올라오면 1 입니다.
    /// 다음 실행에서 1 이 남아 있으면 0 으로 바꿀 기회 없이 끝난 것이므로 비정상 종료로 봅니다. 감지한 표시는 바로 지워 같은 종료를 두 번 보고하지 않습니다.
    /// 모바일은 백그라운드에서 OS 가 앱을 정리하는 것이 크래시가 아니므로, 내릴 때 0 으로 바꿔 그 경우를 빼냅니다.
    /// 데스크톱은 OS 가 백그라운드 앱을 정리하지 않으므로 포커스를 잃어도(Run In Background 꺼짐) 1 을 유지해, 그 사이의 크래시도 잡습니다.
    /// <para>
    /// 잡히는 것: 네이티브 크래시, 포그라운드에서 메모리 부족으로 종료(iOS jetsam), 멈춰서 사용자가 강제 종료(ANR 포함), 작업 관리자 강제 종료, 정전.
    /// 잡히지 않는 것: 이 컴포넌트가 초기화되기 전의 크래시, 모바일 백그라운드에서의 크래시. Android 에서 전면 광고나 결제 화면처럼 다른 Activity 가 위에 떠 OnApplicationPause(true) 가 온 동안의 크래시도 놓칩니다.
    /// C# 예외는 앱을 종료시키지 않으므로 대상이 아니지만 세션 로그에는 남습니다.
    /// WebGL 은 탭을 닫아도 종료 신호가 오지 않아 매번 오탐하므로 동작하지 않습니다.
    /// </para>
    /// <para>
    /// 모바일에는 Unity 가 남기는 로그 파일이 없어 세션 로그를 직접 씁니다. 에러 계열은 즉시 내보내 크래시 직전 로그가 남게 합니다.
    /// Log.Info, Log.Warning 은 릴리스 빌드에서 호출 자체가 빠지므로, 릴리스 세션 로그에는 에러와 Debug.Log 로 직접 남긴 로그, Unity 자체 로그만 남습니다.
    /// </para>
    /// <para>
    /// 비정상 종료를 알아채면 보고서를 pending 폴더로 옮기고 CrashDetected 를 알립니다. 보내는 것은 HasConsent 가 true 이고 Sender 가 있을 때만 합니다.
    /// 수집 동의를 약관에서 받는다면 인스펙터에서 켜 두고, 팝업으로 받는다면 동의한 뒤 코드에서 HasConsent 를 true 로 바꾸세요. 그때 쌓인 보고서를 보냅니다.
    /// 보내지 못한 보고서는 MaxPendingReports 개까지 남겨 다음 실행에서 다시 보내고, MaxSendAttempts 번의 실행에서 실패한 보고서는 버립니다(실패는 실행마다 한 번만 셉니다). 너무 큰 보고서 하나가 뒤의 보고서를 영영 막지 않게 하기 위해서입니다.
    /// 보내는 중에 HasConsent 를 false 로 바꿔도 이미 시작한 전송은 취소하지 않습니다.
    /// </para>
    /// <para>
    /// 데스크톱에서 게임을 두 개 띄우면 먼저 실행된 쪽이 남긴 1 을 비정상 종료로 착각하고 같은 파일을 함께 쓰게 됩니다.
    /// 그래서 실행 중에는 잠금 파일을 독점으로 열어 두고, 열지 못하거나 표시에 남은 프로세스가 아직 살아 있으면 이 실행에서는 동작하지 않습니다.
    /// 에디터에서는 플레이를 멈추는 것도 종료라 오탐 여지가 있어 기본으로 꺼 둡니다(Run In Editor).
    /// DontDestroyOnLoad 로 씬 전환에도 남으며, 둘 이상 있으면 먼저 초기화된 하나만 동작합니다.
    /// </para>
    /// </remarks>
    [DefaultExecutionOrder(-32000)]
    [DisallowMultipleComponent]
    public sealed class CrashReporter : MonoBehaviour
    {
        #region Constants

        internal const string SessionLogFileName = "session.log";

        private const string MarkerFileName = "running.flag";
        private const string PreviousLogFileName = "previous_session.log";
        private const string PendingFolderName = "pending";
        private const string ReportFileName = "report.json";
        private const string LockFileName = "instance.lock";

        //== 전송 구현이 끝내 결과를 알리지 않으면 이 시간 뒤에 다시 보낼 수 있게 풀어 줍니다.
        private const float SendTimeoutSeconds = 120f;

        //== 일반 로그를 모아 두는 최대 시간. 짧을수록 크래시 직전 일반 로그가 더 남지만 파일 쓰기가 잦아집니다.
        private const float FlushIntervalSeconds = 0.5f;

        #endregion

        #region Static

        /// <summary>동작 중인 인스턴스. 없으면 null 입니다.</summary>
        public static CrashReporter Instance { get; private set; }

        #endregion

        #region Serialized Fields

        [Tooltip("로그 수집과 전송에 사용자가 동의했는지. 약관에서 받았다면 켜 두고, 팝업으로 받는다면 동의 후 코드에서 HasConsent 를 바꾸세요.")]
        [SerializeField] private bool _hasConsent;

        [Tooltip("에디터 플레이에서도 동작할지. 플레이 중지도 종료라 기본으로 꺼 둡니다.")]
        [SerializeField] private bool _runInEditor;

        [Tooltip("persistentDataPath 아래 진단 파일 폴더 이름.")]
        [SerializeField] private string _folderName = "diagnostics";

        [Tooltip("세션 로그 크기 한도(KB). 넘으면 일반 로그는 버리고 에러만 이어 씁니다.")]
        [SerializeField] private int _maxLogKilobytes = 1024;

        [Tooltip("보내지 못한 보고서를 몇 개까지 남길지.")]
        [SerializeField] private int _maxPendingReports = 3;

        [Tooltip("보고서 하나를 몇 번의 실행에 걸쳐 보내 볼지. 실패는 실행마다 한 번만 셉니다. 넘으면 버립니다.")]
        [SerializeField] private int _maxSendAttempts = 5;

        #endregion

        #region Fields

        private readonly List<CrashReport> _pendingReports = new List<CrashReport>();
        private readonly List<CrashReport> _newReports = new List<CrashReport>();
        private Action<CrashReport> _crashDetected;
        private ICrashLogSender _sender;

        private string _directory;
        private string _markerPath;
        private SessionLogWriter _logWriter;
        private string _sessionId;
        private long _startedAtUtcTicks;
        private int _processId;
        private float _lastFlushTime;
        private FileStream _lockStream;
        private bool _isMarkerRunning;
        private bool _isSending;
        private float _sendStartedTime;

        //== 전송마다 올립니다. 시간 초과로 풀린 뒤 늦게 온 결과가 새 전송의 상태를 건드리지 않게 합니다.
        private int _sendGeneration;

        //== 이번 실행에서 이미 실패를 센 보고서. 동의나 Sender 를 다시 정할 때마다 실패 횟수가 늘지 않게 실행당 한 번만 셉니다.
        private readonly HashSet<string> _failedThisRun = new HashSet<string>();
        private bool _hasStarted;

        #endregion

        #region Properties

        /// <summary>이 실행에서 감지와 로그 기록이 동작하는지. 에디터에서 꺼 두었거나, 다른 실행이 살아 있거나, 초기화에 실패하면 false 입니다.</summary>
        public bool IsActive { get; private set; }

        /// <summary>로그 수집과 전송 동의 여부. true 로 바꾸면 쌓인 보고서를 보냅니다.</summary>
        public bool HasConsent
        {
            get { return _hasConsent; }
            set
            {
                _hasConsent = value;
                SendPending();
            }
        }

        /// <summary>보고서를 보낼 전송 구현. 정하면 쌓인 보고서를 보냅니다.</summary>
        public ICrashLogSender Sender
        {
            get { return _sender; }
            set
            {
                _sender = value;
                SendPending();
            }
        }

        /// <summary>아직 보내지 못한 보고서. 오래된 것부터 담깁니다.</summary>
        public IReadOnlyList<CrashReport> PendingReports
        {
            get { return _pendingReports; }
        }

        /// <summary>이번 실행의 세션 로그 경로. 고객 지원에 "로그 보내기" 버튼을 둘 때 씁니다.</summary>
        public string CurrentLogPath
        {
            get { return _directory != null ? Path.Combine(_directory, SessionLogFileName) : null; }
        }

        #endregion

        #region Events

        /// <summary>
        /// 직전 실행의 비정상 종료를 알아챘을 때 Start 에서 발생합니다. 동의 팝업을 띄우는 데 씁니다.
        /// Start 이후에 구독하면 이미 지난 알림은 오지 않으므로 PendingReports 를 확인하세요.
        /// </summary>
        public event Action<CrashReport> CrashDetected
        {
            add { _crashDetected += value; }
            remove { _crashDetected -= value; }
        }

        #endregion

        #region Unity Messages

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Log.Warning("[CrashReporter] 이미 동작 중인 인스턴스가 있어 이 컴포넌트를 지웁니다.", LogColor.Yellow);
                Destroy(this);
                return;
            }

            Instance = this;

            if (transform.parent != null)
            {
                Log.Warning("[CrashReporter] 루트 오브젝트가 아니라 씬 전환 때 함께 사라질 수 있습니다. 루트 오브젝트에 붙이세요.", LogColor.Yellow);
            }
            else
            {
                DontDestroyOnLoad(gameObject);
            }

            if (Application.isEditor && !_runInEditor)
            {
                return;
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            //== 탭을 닫아도 종료 신호가 오지 않아 표시가 늘 1 로 남으므로 동작하지 않습니다.
            return;
#else
            try
            {
                Initialize();
            }
            catch (Exception exception)
            {
                //== 진단 기능 때문에 게임 시작이 막히면 안 됩니다. 1 을 이미 썼다면 0 으로 되돌려 다음 실행이 오탐하지 않게 합니다.
                Log.Error($"[CrashReporter] 초기화 실패. 이번 실행에서는 동작하지 않습니다.\n{exception}", LogColor.Red);
                Shutdown(true);
            }
#endif
        }

        private void Start()
        {
            _hasStarted = true;

            for (int i = 0; i < _newReports.Count; i++)
            {
                RaiseCrashDetected(_newReports[i]);
            }

            _newReports.Clear();
            SendPending();
        }

        private void Update()
        {
            if (_logWriter == null)
            {
                return;
            }

            float now = Time.unscaledTime;
            if (now - _lastFlushTime >= FlushIntervalSeconds)
            {
                _lastFlushTime = now;
                FlushLog();
            }
        }

        private void OnApplicationPause(bool isPaused)
        {
            if (!IsActive)
            {
                return;
            }

            //== 모바일은 백그라운드에서 OS 가 앱을 정리하는 것이 크래시가 아니므로 내려갈 때 0 으로 바꿉니다.
            //== 데스크톱은 OS 가 정리하지 않으므로 표시를 바꾸지 않습니다. 포커스를 잃은 동안의 크래시도 잡기 위해서입니다.
            if (Application.isMobilePlatform)
            {
                WriteMarker(!isPaused);
            }

            FlushLog();
        }

        private void OnApplicationQuit()
        {
            if (IsActive)
            {
                //== 로그 내보내기가 실패해도 표시는 남도록 표시를 먼저 씁니다.
                WriteMarker(false);
                FlushLog();
            }
        }

        private void OnDestroy()
        {
            if (Instance != this)
            {
                return;
            }

            //== 종료가 아닌데 지워졌다면 더는 감지할 수 없으므로 0 으로 남겨 다음 실행이 오탐하지 않게 합니다.
            Shutdown(true);
            Instance = null;
        }

        #endregion

        #region Public API

        /// <summary>동의했고 Sender 가 있으면 쌓인 보고서를 오래된 것부터 하나씩 보냅니다. 실패하면 거기서 멈추고 다음에 다시 시도합니다.</summary>
        public void SendPending()
        {
            if (_isSending && Time.realtimeSinceStartup - _sendStartedTime > SendTimeoutSeconds)
            {
                Log.Warning("[CrashReporter] 전송 구현이 결과를 알리지 않아 다시 보낼 수 있게 풉니다.", LogColor.Yellow);
                _isSending = false;
            }

            if (!_hasStarted || !_hasConsent || _sender == null || _isSending || _pendingReports.Count == 0)
            {
                return;
            }

            CrashReport report = _pendingReports[0];
            _isSending = true;
            _sendStartedTime = Time.realtimeSinceStartup;
            int generation = ++_sendGeneration;

            bool isCompleted = false;
            try
            {
                _sender.Send(report, isSuccess =>
                {
                    //== 전송 구현이 두 번 불러도 한 번만 처리합니다.
                    if (isCompleted)
                    {
                        return;
                    }

                    isCompleted = true;

                    //== 보내는 사이 이 컴포넌트가 파괴됐거나, 시간 초과로 풀린 뒤 늦게 온 결과라면 아무것도 하지 않습니다.
                    if (this == null || generation != _sendGeneration)
                    {
                        return;
                    }

                    OnSendCompleted(report, isSuccess);
                });
            }
            catch (Exception exception)
            {
                Log.Error($"[CrashReporter] 전송 구현에서 예외 발생.\n{exception}", LogColor.Red);
                if (!isCompleted && generation == _sendGeneration)
                {
                    isCompleted = true;
                    _isSending = false;
                }
            }
        }

        /// <summary>쌓인 보고서를 보내지 않고 모두 지웁니다. 사용자가 전송을 거절했을 때 씁니다.</summary>
        public void DiscardPending()
        {
            for (int i = 0; i < _pendingReports.Count; i++)
            {
                DeleteDirectory(_pendingReports[i].Directory);
            }

            _pendingReports.Clear();
        }

        #endregion

        #region Private Helpers - Lifecycle

        private void Initialize()
        {
            _directory = Path.Combine(Application.persistentDataPath, string.IsNullOrEmpty(_folderName) ? "diagnostics" : _folderName);
            Directory.CreateDirectory(_directory);
            _markerPath = Path.Combine(_directory, MarkerFileName);
            _processId = GetCurrentProcessId();

            //== 다른 실행이 있는지는 표시 값과 상관없이 확인합니다. 모바일에서 앱을 내려 0 이 된 동안에도 그 실행은 살아 있습니다.
            SessionMarker.State previous = SessionMarker.Read(_markerPath);
            if (!TryAcquireInstanceLock() || (previous.IsValid && IsOtherInstanceAlive(previous.ProcessId)))
            {
                Log.Warning($"[CrashReporter] 다른 실행이 동작 중이라 이 실행에서는 비정상 종료 감지를 하지 않습니다.", LogColor.Yellow);
                ReleaseInstanceLock();
                _directory = null;
                _markerPath = null;
                return;
            }

            string sessionLogPath = Path.Combine(_directory, SessionLogFileName);
            if (previous.IsValid && previous.IsRunning)
            {
                CrashReport report = MoveToPending(previous, sessionLogPath);
                if (report != null)
                {
                    _newReports.Add(report);
                }
                else if (File.Exists(sessionLogPath))
                {
                    //== 보고서를 만들지 못했어도 크래시 로그는 새 세션 로그에 덮이지 않게 따로 남깁니다.
                    TryReplaceFile(sessionLogPath, Path.Combine(_directory, $"crash_{previous.SessionId}.log"));
                }

                //== 감지한 표시는 바로 지웁니다. 이 뒤에서 초기화가 실패해도 같은 종료를 다음 실행에서 다시 보고하지 않습니다.
                try
                {
                    SessionMarker.Write(_markerPath, false, _processId, previous.SessionId, previous.StartedAtUtcTicks, previous.AppVersion);
                }
                catch (Exception exception)
                {
                    Log.Warning($"[CrashReporter] 감지한 표시를 지우지 못했습니다: {exception.Message}", LogColor.Yellow);
                }
            }
            else if (File.Exists(sessionLogPath))
            {
                //== 정상 종료한 직전 로그도 고객 지원용으로 한 벌 남겨 둡니다.
                ReplaceFile(sessionLogPath, Path.Combine(_directory, PreviousLogFileName));
            }

            LoadPendingReports();
            PrunePendingReports();

            _sessionId = Guid.NewGuid().ToString("N");
            _startedAtUtcTicks = DateTime.UtcNow.Ticks;
            _logWriter = new SessionLogWriter(sessionLogPath, Math.Max(1, _maxLogKilobytes) * 1024L);
            _logWriter.Write(
                $"세션 {_sessionId} 시작. 앱 {Application.version}, Unity {Application.unityVersion}, {Application.platform}, {SystemInfo.deviceModel}, {SystemInfo.operatingSystem}",
                null,
                LogType.Log);

            Application.logMessageReceivedThreaded += OnLogMessageReceived;
            IsActive = true;
            WriteMarker(true);

            if (_newReports.Count > 0)
            {
                Log.Warning($"[CrashReporter] 직전 실행이 비정상 종료됐습니다. 보고서: {_newReports[0]}", LogColor.Yellow);
            }
        }

        private void Shutdown(bool markStopped)
        {
            Application.logMessageReceivedThreaded -= OnLogMessageReceived;

            //== 이 실행이 1 을 쓴 적이 있을 때만 0 으로 되돌립니다. 쓰기 전에 실패했다면 직전 실행의 표시를 건드리지 않습니다.
            if (markStopped && _isMarkerRunning)
            {
                WriteMarker(false);
            }

            IsActive = false;

            if (_logWriter != null)
            {
                try
                {
                    _logWriter.Dispose();
                }
                catch (Exception exception)
                {
                    Log.Warning($"[CrashReporter] 세션 로그 닫기 실패: {exception.Message}", LogColor.Yellow);
                }

                _logWriter = null;
            }

            ReleaseInstanceLock();
        }

        private void WriteMarker(bool isRunning)
        {
            if (_markerPath == null)
            {
                return;
            }

            try
            {
                SessionMarker.Write(_markerPath, isRunning, _processId, _sessionId, _startedAtUtcTicks, Application.version);
                _isMarkerRunning = isRunning;
            }
            catch (Exception exception)
            {
                Log.Error($"[CrashReporter] 실행 중 표시 기록 실패.\n{exception}", LogColor.Red);
            }
        }

        private void FlushLog()
        {
            try
            {
                _logWriter?.Flush();
            }
            catch (Exception exception)
            {
                //== 디스크가 가득 찬 경우 등. 로그 하나 때문에 생명주기 처리가 끊기면 안 됩니다.
                Log.Warning($"[CrashReporter] 세션 로그 내보내기 실패: {exception.Message}", LogColor.Yellow);
            }
        }

        //== 실행 중에 잠금 파일을 독점으로 열어 둡니다. 다른 실행이 열고 있으면 실패합니다.
        //== 플랫폼에 따라 독점 열기가 프로세스 사이에서 지켜지지 않을 수 있어, 표시의 프로세스 확인과 함께 씁니다.
        private bool TryAcquireInstanceLock()
        {
            try
            {
                _lockStream = new FileStream(Path.Combine(_directory, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException)
            {
                _lockStream = null;
                return false;
            }
        }

        private void ReleaseInstanceLock()
        {
            if (_lockStream == null)
            {
                return;
            }

            try
            {
                _lockStream.Dispose();
            }
            catch (Exception)
            {
            }

            _lockStream = null;
        }

        //== 어느 스레드에서든 불립니다. 유니티 API 를 쓰지 않습니다.
        private void OnLogMessageReceived(string condition, string stackTrace, LogType type)
        {
            SessionLogWriter writer = _logWriter;
            if (writer == null)
            {
                return;
            }

            try
            {
                writer.Write(condition, stackTrace, type);
            }
            catch (Exception)
            {
                //== 로그 기록 실패를 다시 로그로 남기면 이 콜백이 다시 불려 끝없이 돕니다.
            }
        }

        #endregion

        #region Private Helpers - Reports

        private CrashReport MoveToPending(SessionMarker.State previous, string sessionLogPath)
        {
            string sessionId = string.IsNullOrEmpty(previous.SessionId) ? Guid.NewGuid().ToString("N") : previous.SessionId;
            string reportDirectory = Path.Combine(_directory, PendingFolderName, sessionId);

            try
            {
                Directory.CreateDirectory(reportDirectory);

                if (File.Exists(sessionLogPath))
                {
                    ReplaceFile(sessionLogPath, Path.Combine(reportDirectory, SessionLogFileName));
                }

                //== 같은 세션을 다시 감지했다면(표시를 지우지 못한 경우) 기존 실패 횟수를 이어 갑니다.
                int previousAttempts = 0;
                string existingReportPath = Path.Combine(reportDirectory, ReportFileName);
                if (File.Exists(existingReportPath))
                {
                    CrashReport.Data existing = JsonUtility.FromJson<CrashReport.Data>(File.ReadAllText(existingReportPath, Encoding.UTF8));
                    previousAttempts = existing != null ? existing.sendAttempts : 0;
                }

                CrashReport.Data data = new CrashReport.Data
                {
                    sendAttempts = previousAttempts,
                    sessionId = sessionId,
                    startedAtUtcTicks = previous.StartedAtUtcTicks,
                    detectedAtUtcTicks = DateTime.UtcNow.Ticks,
                    appVersion = previous.AppVersion,
                    unityVersion = Application.unityVersion,
                    platform = Application.platform.ToString(),
                    deviceModel = SystemInfo.deviceModel,
                    operatingSystem = SystemInfo.operatingSystem
                };

                File.WriteAllText(Path.Combine(reportDirectory, ReportFileName), JsonUtility.ToJson(data), new UTF8Encoding(false));
                return new CrashReport(data, reportDirectory);
            }
            catch (Exception exception)
            {
                Log.Error($"[CrashReporter] 보고서 준비 실패.\n{exception}", LogColor.Red);
                return null;
            }
        }

        private void LoadPendingReports()
        {
            _pendingReports.Clear();

            string pendingRoot = Path.Combine(_directory, PendingFolderName);
            if (!Directory.Exists(pendingRoot))
            {
                return;
            }

            string[] directories = Directory.GetDirectories(pendingRoot);
            for (int i = 0; i < directories.Length; i++)
            {
                try
                {
                    string reportPath = Path.Combine(directories[i], ReportFileName);
                    CrashReport.Data data = File.Exists(reportPath)
                        ? JsonUtility.FromJson<CrashReport.Data>(File.ReadAllText(reportPath, Encoding.UTF8))
                        : null;

                    if (data == null)
                    {
                        //== 정보 파일이 없는 폴더는 보고서를 만들다 꺼진 조각입니다.
                        DeleteDirectory(directories[i]);
                        continue;
                    }

                    //== 이번에 감지한 보고서는 CrashDetected 로 넘길 객체와 같은 인스턴스를 씁니다.
                    CrashReport existing = _newReports.Find(r => string.Equals(r.Directory, directories[i], StringComparison.OrdinalIgnoreCase));
                    _pendingReports.Add(existing ?? new CrashReport(data, directories[i]));
                }
                catch (Exception exception)
                {
                    Log.Warning($"[CrashReporter] 보고서 '{directories[i]}' 를 읽지 못해 지웁니다.\n{exception}", LogColor.Yellow);
                    DeleteDirectory(directories[i]);
                }
            }

            _pendingReports.Sort((a, b) => a.DetectedAtUtc.CompareTo(b.DetectedAtUtc));
        }

        //== 오래된 것부터 지워 최신 보고서를 남깁니다.
        private void PrunePendingReports()
        {
            int max = Math.Max(1, _maxPendingReports);
            while (_pendingReports.Count > max)
            {
                CrashReport oldest = _pendingReports[0];
                _pendingReports.RemoveAt(0);
                _newReports.Remove(oldest);
                DeleteDirectory(oldest.Directory);
            }
        }

        private void OnSendCompleted(CrashReport report, bool isSuccess)
        {
            _isSending = false;

            if (!isSuccess)
            {
                CrashReport.Data data = report.GetData();
                if (!_failedThisRun.Add(report.SessionId))
                {
                    Log.Warning($"[CrashReporter] 보고서 {report.SessionId} 전송 실패. 다음 실행에서 다시 보냅니다.", LogColor.Yellow);
                    return;
                }

                data.sendAttempts++;

                if (data.sendAttempts >= Math.Max(1, _maxSendAttempts))
                {
                    Log.Warning($"[CrashReporter] 보고서 {report.SessionId} 를 {data.sendAttempts}번 보내지 못해 버립니다.", LogColor.Yellow);
                    _pendingReports.Remove(report);
                    DeleteDirectory(report.Directory);

                    //== 버린 보고서 뒤에 남은 것을 이어서 보냅니다.
                    SendPending();
                    return;
                }

                try
                {
                    File.WriteAllText(Path.Combine(report.Directory, ReportFileName), JsonUtility.ToJson(data), new UTF8Encoding(false));
                }
                catch (Exception exception)
                {
                    Log.Warning($"[CrashReporter] 전송 실패 횟수 기록 실패: {exception.Message}", LogColor.Yellow);
                }

                Log.Warning($"[CrashReporter] 보고서 {report.SessionId} 전송 실패({data.sendAttempts}번째). 다음 실행에서 다시 보냅니다.", LogColor.Yellow);
                return;
            }

            _pendingReports.Remove(report);
            DeleteDirectory(report.Directory);
            Log.Info($"[CrashReporter] 보고서 {report.SessionId} 를 보냈습니다.");

            //== 다음 보고서를 이어서 보냅니다.
            SendPending();
        }

        private void RaiseCrashDetected(CrashReport report)
        {
            Action<CrashReport> handlers = _crashDetected;
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<CrashReport>)list[i]).Invoke(report);
                }
                catch (Exception exception)
                {
                    Log.Error($"[CrashReporter] CrashDetected 구독자에서 예외 발생: {exception}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Private Helpers - Platform

        private static int GetCurrentProcessId()
        {
            try
            {
                using (System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess())
                {
                    return process.Id;
                }
            }
            catch (Exception)
            {
                //== 프로세스 정보를 주지 않는 플랫폼에서는 0 으로 두고 다른 실행 확인을 건너뜁니다.
                return 0;
            }
        }

        //== 데스크톱에서만 게임을 둘 띄울 수 있습니다. 재부팅 뒤 같은 번호를 다른 프로그램이 받았을 수 있어 프로세스 이름까지 비교합니다.
        private bool IsOtherInstanceAlive(int processId)
        {
#if UNITY_STANDALONE
            if (processId <= 0 || processId == _processId)
            {
                return false;
            }

            try
            {
                using (System.Diagnostics.Process other = System.Diagnostics.Process.GetProcessById(processId))
                using (System.Diagnostics.Process current = System.Diagnostics.Process.GetCurrentProcess())
                {
                    try
                    {
                        return !other.HasExited && string.Equals(other.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception)
                    {
                        //== 프로세스는 있는데 이름을 읽지 못하는 플랫폼에서는 살아 있는 것으로 봅니다. 살아 있는 실행을 크래시로 보고하는 것보다 낫습니다.
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                //== 해당 번호의 프로세스가 없으면 예외가 납니다.
                return false;
            }
#else
            return false;
#endif
        }

        private static void ReplaceFile(string source, string destination)
        {
            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            File.Move(source, destination);
        }

        private static void TryReplaceFile(string source, string destination)
        {
            try
            {
                ReplaceFile(source, destination);
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReporter] '{source}' 보존 실패: {exception.Message}", LogColor.Yellow);
            }
        }

        private static void DeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[CrashReporter] '{path}' 삭제 실패.\n{exception}", LogColor.Yellow);
            }
        }

        #endregion
    }
}
