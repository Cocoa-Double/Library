#if (UNITY_STANDALONE_WIN && !UNITY_EDITOR) || UNITY_EDITOR_WIN
#define COCOALIB_WINDOWS_POWER
#endif

using System;
using System.Threading;
using UnityEngine;

#if COCOALIB_WINDOWS_POWER
using System.Runtime.InteropServices;
using AOT;
#endif

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 기기가 절전(노트북 덮개 닫기, 절전 메뉴, 최대 절전)에 들어가고 깨어나는 것을 운영체제 신호로 알려 줍니다. 현재 Windows 8 이상만 지원합니다.
    /// </summary>
    /// <remarks>
    /// 절전하는 동안에는 게임 프로세스가 멈춥니다. 깨어난 뒤 게임 안에서는 기기 시계만 크게 뛰어 있어 "절전했다 깨어남"과 "사용자가 시계를 앞으로 옮김"을 구분할 수 없습니다.
    /// 운영체제가 직접 알려 주는 이 신호로 둘을 구분합니다.
    /// <para>
    /// 덮개 자체가 아니라 절전 진입을 알립니다. 덮개를 닫아도 "아무 것도 안 함"으로 설정된 PC 는 잠들지 않으므로 알릴 것이 없습니다.
    /// Windows 는 절전 직전 앱에 약 2초를 주므로, Suspended 이벤트는 깨어난 뒤에야 메인 스레드에서 발생할 수 있습니다. 순서는 Suspended 다음 Resumed 로 지켜집니다.
    /// 절전 직전에 반드시 끝내야 하는 일이 아니라, 절전이 있었다는 사실에 대응하는 용도로 쓰세요.
    /// </para>
    /// <para>
    /// SuspendCount 와 TransitionCount 는 운영체제 신호를 받는 즉시(메인 스레드를 기다리지 않고) 늘어나며 어느 스레드에서 읽어도 됩니다.
    /// 깨어난 직후 같은 프레임 안에서 다른 코드가 먼저 돌아도, 이 값을 비교하면 그 사이 절전이 있었는지 알 수 있습니다.
    /// 어떤 값이 "절전 전 상태"인지 확인하려면 TransitionCount 를 쓰세요. 절전 신호 직후 실제로 멈추기 전(약 2초)에 기록한 값도 복귀 때 다시 바뀌어 걸러집니다.
    /// </para>
    /// <para>
    /// Modern Standby(S0 저전력 대기)를 쓰는 노트북은 절전 방식이 달라 이 신호가 항상 오지 않을 수 있습니다. 대상 기기에서 한 번은 확인하고, 시간 기반 안전장치를 함께 두세요.
    /// macOS, Linux 는 네이티브 플러그인이 필요해 지원하지 않습니다. 모바일은 잠들기 전에 앱이 백그라운드로 내려가므로 AppLifecycle.PauseChanged 로 충분합니다.
    /// 지원하지 않는 플랫폼에서는 IsSupported 가 false 이고 이벤트가 발생하지 않습니다.
    /// </para>
    /// </remarks>
    public static class SystemPower
    {
        #region Static Fields

        private static Action _suspended;
        private static Action _resumed;

        //== 운영체제 콜백 스레드에서 늘리고 메인 스레드에서 읽습니다. Interlocked 와 Volatile 로만 다룹니다.
        private static int _suspendCount;
        private static int _transitionCount;
        private static int _pendingSuspends;
        private static int _pendingResumes;

        private static bool _isStarted;
        private static SystemPowerDriver _driver;
        private static int _mainThreadId;

        #endregion

        #region Properties

        /// <summary>이 플랫폼에서 절전 신호를 받고 있는지. EnsureStarted 를 부르기 전에는 false 입니다.</summary>
        public static bool IsSupported { get; private set; }

        /// <summary>앱 실행 이후 기기가 절전에 들어간 횟수. 어느 스레드에서 읽어도 됩니다.</summary>
        public static int SuspendCount
        {
            get { return Volatile.Read(ref _suspendCount); }
        }

        /// <summary>절전 진입과 복귀 신호를 모두 센 값. 어떤 시점 이후 절전이 끼었는지 비교할 때 씁니다. 어느 스레드에서 읽어도 됩니다.</summary>
        public static int TransitionCount
        {
            get { return Volatile.Read(ref _transitionCount); }
        }

        #endregion

        #region Events

        /// <summary>기기가 절전에 들어갔을 때 메인 스레드에서 발생합니다. 깨어난 뒤에 발생할 수 있습니다.</summary>
        public static event Action Suspended
        {
            add
            {
                EnsureStarted();
                _suspended += value;
            }
            remove
            {
                _suspended -= value;
            }
        }

        /// <summary>기기가 절전에서 깨어났을 때 메인 스레드에서 발생합니다.</summary>
        public static event Action Resumed
        {
            add
            {
                EnsureStarted();
                _resumed += value;
            }
            remove
            {
                _resumed -= value;
            }
        }

        #endregion

        #region Public API

        /// <summary>운영체제 신호 구독을 시작합니다. 여러 번 불러도 한 번만 등록합니다. 플레이 중 메인 스레드에서만 시작하고, 그 밖에서는 아무 일도 하지 않습니다.</summary>
        public static void EnsureStarted()
        {
            if (_isStarted || AppLifecycle.IsQuitting)
            {
                return;
            }

            //== GameObject 를 만들어야 하므로 메인 스레드가 아니면 시작하지 않습니다. 네트워크 콜백 스레드에서 불려도 예외로 끊기지 않게 합니다.
            if (_mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                Log.Warning("[SystemPower] 메인 스레드가 아니라 시작하지 않습니다. 메인 스레드에서 다시 불러 주세요.", LogColor.Yellow);
                return;
            }

            //== 에디트 모드(에디터 툴, EditMode 테스트)에서는 DontDestroyOnLoad 를 쓸 수 없고 종료 신호도 오지 않습니다.
            if (!Application.isPlaying)
            {
                return;
            }

            _isStarted = true;

            //== 실패해도 종료 때 상태를 되돌려, 도메인 리로드를 끈 에디터의 다음 플레이에서 다시 시도하게 합니다.
            Application.quitting -= Stop;
            Application.quitting += Stop;

            IsSupported = Register();
            if (!IsSupported)
            {
                return;
            }

            //== 콜백은 운영체제 스레드에서 오므로, 이벤트는 매 프레임 메인 스레드에서 꺼내 발생시킵니다.
            //== 플레이 중 재컴파일 뒤에는 살아남은 드라이버가 OnEnable 에서 먼저 붙으므로 새로 만들지 않습니다.
            if (_driver != null)
            {
                return;
            }

            try
            {
                GameObject host = new GameObject("[Cocoa.Lib] SystemPower");
                UnityEngine.Object.DontDestroyOnLoad(host);
                _driver = host.AddComponent<SystemPowerDriver>();
            }
            catch (Exception e)
            {
                //== 드라이버 없이 등록만 남으면 이벤트가 영영 발생하지 않으므로 시작 전 상태로 되돌립니다.
                Log.Error($"[SystemPower] 드라이버 생성 실패: {e}", LogColor.Red);
                Stop();
            }
        }

        #endregion

        #region Internal

        //== SystemPowerDriver.Update 에서 매 프레임 부릅니다. 쌓인 신호가 없으면 정수 두 개만 읽고 끝납니다.
        internal static void Pump()
        {
            //== 대부분의 프레임에는 쌓인 신호가 없습니다. 메모리 장벽이 드는 Exchange 대신 읽기만으로 먼저 걸러냅니다.
            //== 읽은 직후에 신호가 들어와도 다음 프레임에 꺼내므로 빠지지 않습니다.
            if (Volatile.Read(ref _pendingResumes) == 0 && Volatile.Read(ref _pendingSuspends) == 0)
            {
                return;
            }

            //== 복귀를 먼저 꺼내야 합니다. 복귀 신호는 항상 짝이 되는 절전 신호 뒤에 쌓이므로, 이렇게 하면 꺼낸 복귀의 짝 절전이 반드시 같은 배치에 들어와 순서가 지켜집니다.
            int resumes = Interlocked.Exchange(ref _pendingResumes, 0);
            int suspends = Interlocked.Exchange(ref _pendingSuspends, 0);

            for (int i = 0; i < suspends; i++)
            {
                Raise(_suspended, nameof(Suspended));
            }

            for (int i = 0; i < resumes; i++)
            {
                Raise(_resumed, nameof(Resumed));
            }
        }

        //== SystemPowerDriver.OnEnable 에서 부릅니다. 이미 다른 드라이버가 있으면 false 를 돌려 중복을 지우게 합니다.
        internal static bool AttachDriver(SystemPowerDriver driver)
        {
            if (_driver != null && _driver != driver)
            {
                return false;
            }

            _driver = driver;
            return true;
        }

        internal static void DetachDriver(SystemPowerDriver driver)
        {
            if (_driver == driver)
            {
                _driver = null;
            }
        }

        #endregion

        #region Private Helpers

        private static void OnSuspendSignal()
        {
            Interlocked.Increment(ref _suspendCount);
            Interlocked.Increment(ref _transitionCount);
            Interlocked.Increment(ref _pendingSuspends);
        }

        private static void OnResumeSignal()
        {
            Interlocked.Increment(ref _transitionCount);
            Interlocked.Increment(ref _pendingResumes);
        }

        private static void Stop()
        {
            Unregister();
            _isStarted = false;
            IsSupported = false;

            if (_driver != null)
            {
                UnityEngine.Object.Destroy(_driver.gameObject);
            }

            _driver = null;
        }

        private static void Raise(Action handlers, string eventName)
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
                    ((Action)list[i]).Invoke();
                }
                catch (Exception e)
                {
                    Log.Error($"[SystemPower] {eventName} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Platform - Windows

#if COCOALIB_WINDOWS_POWER
        private const uint DeviceNotifyCallback = 2;
        private const uint PbtApmSuspend = 0x4;
        private const uint PbtApmResumeSuspend = 0x7;
        private const uint PbtApmResumeAutomatic = 0x12;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint DeviceNotifyCallbackRoutine(IntPtr context, uint type, IntPtr setting);

        //== 네이티브 쪽이 이 대리자를 가리키므로 GC 가 수거하지 않게 정적 필드로 붙잡아 둡니다.
        private static readonly DeviceNotifyCallbackRoutine _callback = OnPowerCallback;

        private static IntPtr _registration;
        private static IntPtr _subscribeParameters;

        [DllImport("powrprof.dll")]
        private static extern uint PowerRegisterSuspendResumeNotification(uint flags, IntPtr recipient, out IntPtr registrationHandle);

        [DllImport("powrprof.dll")]
        private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registrationHandle);

        private static bool Register()
        {
            if (_registration != IntPtr.Zero)
            {
                return true;
            }

            try
            {
                //== DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS { Callback, Context }. 등록이 살아 있는 동안 주소가 바뀌지 않도록 비관리 메모리에 둡니다.
                _subscribeParameters = Marshal.AllocHGlobal(IntPtr.Size * 2);
                Marshal.WriteIntPtr(_subscribeParameters, 0, Marshal.GetFunctionPointerForDelegate(_callback));
                Marshal.WriteIntPtr(_subscribeParameters, IntPtr.Size, IntPtr.Zero);

                uint result = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, _subscribeParameters, out _registration);
                if (result == 0)
                {
                    return true;
                }

                Log.Warning($"[SystemPower] 절전 알림 등록 실패: 오류 코드 {result}", LogColor.Yellow);
            }
            catch (Exception e)
            {
                //== Windows 7 이하는 이 함수가 없어 EntryPointNotFoundException 이 납니다.
                Log.Warning($"[SystemPower] 절전 알림을 지원하지 않는 환경입니다: {e.Message}", LogColor.Yellow);
            }

            FreeParameters();
            _registration = IntPtr.Zero;
            return false;
        }

        private static void Unregister()
        {
            if (_registration != IntPtr.Zero)
            {
                //== 해제가 실행 중인 콜백을 기다리는지는 문서에 없습니다. 콜백은 구조체를 읽지 않고 카운터만 올리므로 바로 해제해도 위험이 낮습니다.
                try
                {
                    PowerUnregisterSuspendResumeNotification(_registration);
                }
                catch (Exception e)
                {
                    Log.Error($"[SystemPower] 절전 알림 해제 실패: {e.Message}", LogColor.Red);
                }

                _registration = IntPtr.Zero;
            }

            FreeParameters();
        }

        private static void FreeParameters()
        {
            if (_subscribeParameters != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_subscribeParameters);
                _subscribeParameters = IntPtr.Zero;
            }
        }

        //== 운영체제 스레드에서 불립니다. IL2CPP 에서 네이티브가 부를 수 있도록 MonoPInvokeCallback 을 붙이고, 유니티 API 는 쓰지 않습니다.
        [MonoPInvokeCallback(typeof(DeviceNotifyCallbackRoutine))]
        private static uint OnPowerCallback(IntPtr context, uint type, IntPtr setting)
        {
            switch (type)
            {
                case PbtApmSuspend:
                    OnSuspendSignal();
                    break;

                //== 사용자가 깨우면 Automatic 다음 ResumeSuspend 가 연달아 오므로 Automatic 하나만 복귀로 셉니다.
                //== 원격 깨우기는 Automatic 만 옵니다.
                case PbtApmResumeAutomatic:
                    OnResumeSignal();
                    break;

                case PbtApmResumeSuspend:
                    break;
            }

            return 0;
        }

#if UNITY_EDITOR
        //== 플레이 중 스크립트를 다시 컴파일하면 콜백이 가리키던 코드가 사라집니다. 그 전에 운영체제 등록을 풀어 에디터가 죽지 않게 합니다.
        [UnityEditor.InitializeOnLoadMethod]
        private static void HookAssemblyReload()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Unregister;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Unregister;
        }
#endif
#else
        private static bool Register()
        {
            return false;
        }

        private static void Unregister()
        {
        }
#endif

        #endregion

        #region Initialization

        //== EnsureStarted 가 메인 스레드인지 확인하는 데 씁니다. 플레이어와 에디터 모두에서 돕니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureMainThread()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

#if UNITY_EDITOR
        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 구독과 쌓인 신호가 남지 않게 합니다.
        //== 운영체제 등록은 플레이 종료 때 Application.quitting 에서 이미 풀립니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _suspended = null;
            _resumed = null;
            Interlocked.Exchange(ref _pendingSuspends, 0);
            Interlocked.Exchange(ref _pendingResumes, 0);
        }
#endif

        #endregion
    }
}
