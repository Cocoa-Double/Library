#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using System.Threading;

using AOT;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 트레이 아이콘, 맨 위 유지 훅, 디스플레이 변경 감지를 맡는 전용 메시지 스레드. Windows 플레이어에서만 컴파일됩니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 왜 따로 스레드를 두나: 트레이 메뉴(TrackPopupMenu)는 메뉴가 닫힐 때까지 그 스레드의 메시지 루프를 붙잡습니다. 유니티 메인 스레드에서 띄우면 그동안 게임이 멈춥니다.
    /// 또 WINEVENT_OUTOFCONTEXT 훅은 훅을 건 스레드에 메시지 루프가 있어야 콜백이 옵니다.
    /// </para>
    /// <para>
    /// 메시지 창은 HWND_MESSAGE 가 아니라 보이지 않는 0 크기 팝업(WS_EX_TOOLWINDOW)입니다. 메시지 전용 창은 전경 창이 될 수 없어
    /// TrackPopupMenu 전에 SetForegroundWindow 가 실패하고, 그러면 메뉴 밖을 눌러도 메뉴가 닫히지 않습니다. 또 WM_DISPLAYCHANGE 같은 방송 메시지는 최상위 창에만 옵니다.
    /// </para>
    /// <para>
    /// 이 스레드는 유니티 API 를 쓰지 않습니다. 메인 스레드와는 Interlocked, Volatile, lock 으로 값을 주고받고, 메뉴 클릭은 DesktopTray 의 대기열에 넣어 메인 스레드가 처리합니다.
    /// 모든 네이티브 콜백은 정적 메서드에 [MonoPInvokeCallback] 을 붙이고 대리자를 정적 필드로 붙잡아 둡니다.
    /// </para>
    /// </remarks>
    internal static class DesktopMessageThread
    {
        #region Constants

        private const uint WmAppTrayCallback = DesktopNative.WM_APP + 1;
        private const uint WmAppQuit = DesktopNative.WM_APP + 2;
        private const uint WmAppSyncTray = DesktopNative.WM_APP + 3;
        private const uint TrayIconId = 1;
        private const uint SpiSetWorkArea = 0x002F;
        private const int JoinTimeoutMilliseconds = 2000;
        private const int StartTimeoutMilliseconds = 2000;
        private const int MaxTooltipLength = 127;

        //== 로그인 직후처럼 탐색기(작업 표시줄)가 아직 준비되지 않으면 NIM_ADD 가 실패합니다. 이 간격으로 이 횟수까지 다시 시도합니다.
        private const uint TrayRetryTimerId = 1;
        private const uint TrayRetryIntervalMilliseconds = 2000;
        private const int MaxTrayRetries = 10;

        #endregion

        #region Static Fields - Shared With Main Thread

        //== IntPtr 는 Interlocked 가 64 비트로 읽고 쓰도록 long 으로 담습니다.
        private static long _messageWindow;
        private static long _mainWindow;
        private static int _keepTopmost;
        private static int _displayChangeCount;

        private static readonly object TrayLock = new object();
        private static bool _trayWanted;
        private static string _trayTooltip = string.Empty;
        private static string _trayIconPath = string.Empty;

        private static DesktopTrayMenuSnapshot _menu = DesktopTrayMenuSnapshot.Empty;

        private static Thread _thread;

        //== Stop 이 끝내라고 요청했는지. 요청 뒤에도 살아 있는 스레드는 "정리 중" 이라 새로 시작하지 않습니다.
        private static bool _stopRequested;
        private static bool _warnedStillStopping;

        #endregion

        #region Static Fields - Message Thread Only

        private static IntPtr _previousWndProc;
        private static IntPtr _hook;
        private static uint _taskbarCreatedMessage;
        private static bool _trayAdded;
        private static int _trayRetryCount;
        private static bool _trayRetryTimerActive;
        private static string _loadedIconPath = string.Empty;
        private static IntPtr _ownedIcon;
        private static IntPtr _currentIcon;

        private static readonly DesktopNative.WndProc WndProcDelegate = OnWndProc;
        private static readonly DesktopNative.WinEventProc WinEventDelegate = OnWinEvent;

        #endregion

        #region Properties

        /// <summary>WM_DISPLAYCHANGE, WM_DPICHANGED, 작업 영역 변경을 받을 때마다 늘어납니다. 어느 스레드에서 읽어도 됩니다.</summary>
        public static int DisplayChangeCount
        {
            get { return Volatile.Read(ref _displayChangeCount); }
        }

        public static bool IsRunning
        {
            get { return _thread != null && _thread.IsAlive; }
        }

        #endregion

        #region Public Methods - Main Thread

        /// <summary>
        /// 스레드를 시작합니다. 이미 돌고 있으면 아무 것도 하지 않습니다. 메시지 창이 준비될 때까지 최대 2 초 기다립니다.
        /// 이전 Stop 이 시간 초과로 끝나 아직 정리 중인 스레드가 있으면 시작하지 않고 false 를 돌려줍니다. 호출한 쪽이 나중에 다시 시도합니다.
        /// </summary>
        public static bool Start()
        {
            Thread previous = _thread;
            if (previous != null && previous.IsAlive)
            {
                if (!_stopRequested)
                {
                    return true;
                }

                //== 두 스레드가 아이콘·훅·정적 상태를 함께 쓰면 안 되므로 정리가 끝날 때까지 기다립니다.
                if (!_warnedStillStopping)
                {
                    _warnedStillStopping = true;
                    Cocoa.Lib.Util.Log.Warning("[DesktopMessageThread] 이전 메시지 스레드가 아직 끝나지 않아 새로 시작하지 않습니다. 끝나면 다시 시도합니다.");
                }

                return false;
            }

            _stopRequested = false;
            _warnedStillStopping = false;

            //== 시간 초과로 먼저 돌아와도 스레드가 나중에 Set 할 수 있어 이벤트를 여기서 Dispose 하지 않습니다(GC 에 맡김). 스레드 쪽 Set 도 예외를 삼킵니다.
            ManualResetEvent ready = new ManualResetEvent(false);
            _thread = new Thread(Run) { IsBackground = true, Name = "CocoaLib.Desktop.MessageThread" };
            _thread.Start(ready);
            ready.WaitOne(StartTimeoutMilliseconds);
            return true;
        }

        /// <summary>스레드를 끝냅니다. 트레이 아이콘을 지우고 훅을 풀고 최대 2 초 기다립니다.</summary>
        public static void Stop()
        {
            Thread thread = _thread;
            if (thread == null)
            {
                return;
            }

            _stopRequested = true;
            IntPtr window = new IntPtr(Interlocked.Read(ref _messageWindow));
            if (window != IntPtr.Zero)
            {
                DesktopNative.PostMessage(window, WmAppQuit, IntPtr.Zero, IntPtr.Zero);
            }

            if (thread.IsAlive && !thread.Join(JoinTimeoutMilliseconds))
            {
                //== 참조를 남겨 둬 Start 가 살아 있는 이전 스레드를 알아보게 합니다. 배경 스레드라 프로세스 종료는 막지 않습니다.
                Cocoa.Lib.Util.Log.Warning("[DesktopMessageThread] 메시지 스레드가 2 초 안에 끝나지 않았습니다.");
                return;
            }

            _thread = null;
        }

        public static void SetMainWindow(IntPtr hwnd)
        {
            long previous = Interlocked.Exchange(ref _mainWindow, hwnd.ToInt64());

            //== 아이콘을 유니티 창에서 가져오므로, 창을 처음 알게 되면 트레이 아이콘을 다시 맞춥니다.
            if (previous != hwnd.ToInt64())
            {
                Post(WmAppSyncTray);
            }
        }

        public static void SetKeepTopmost(bool keep)
        {
            Interlocked.Exchange(ref _keepTopmost, keep ? 1 : 0);
        }

        public static void SetTray(bool visible, string tooltip, string iconPath)
        {
            lock (TrayLock)
            {
                _trayWanted = visible;
                _trayTooltip = tooltip ?? string.Empty;
                _trayIconPath = iconPath ?? string.Empty;
            }

            Post(WmAppSyncTray);
        }

        public static void SetMenu(DesktopTrayMenuSnapshot snapshot)
        {
            Volatile.Write(ref _menu, snapshot ?? DesktopTrayMenuSnapshot.Empty);
        }

        #endregion

        #region Private Methods - Thread

        private static void Post(uint message)
        {
            IntPtr window = new IntPtr(Interlocked.Read(ref _messageWindow));
            if (window != IntPtr.Zero)
            {
                DesktopNative.PostMessage(window, message, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private static void Run(object state)
        {
            ManualResetEvent ready = (ManualResetEvent)state;
            IntPtr window = IntPtr.Zero;
            try
            {
                window = DesktopNative.CreateWindowEx((uint)DesktopNative.WS_EX_TOOLWINDOW, "STATIC", "CocoaLib.Desktop", unchecked((uint)DesktopNative.WS_POPUP), 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, DesktopNative.GetModuleHandle(null), IntPtr.Zero);
                if (window != IntPtr.Zero)
                {
                    //== STATIC 창 클래스의 프로시저를 바꿔 끼웁니다(서브클래싱). 처리하지 않은 메시지는 원래 프로시저로 넘깁니다.
                    _previousWndProc = DesktopNative.SetWindowProc(window, Marshal.GetFunctionPointerForDelegate(WndProcDelegate));
                    _taskbarCreatedMessage = DesktopNative.RegisterWindowMessage("TaskbarCreated");
                    _hook = DesktopNative.SetWinEventHook(DesktopNative.EVENT_SYSTEM_FOREGROUND, DesktopNative.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, WinEventDelegate, 0, 0, DesktopNative.WINEVENT_OUTOFCONTEXT | DesktopNative.WINEVENT_SKIPOWNPROCESS);
                    Interlocked.Exchange(ref _messageWindow, window.ToInt64());
                    SyncTray(window);
                }
            }
            catch (Exception)
            {
                window = IntPtr.Zero;
            }
            finally
            {
                try
                {
                    ready.Set();
                }
                catch (Exception)
                {
                    //== 기다리던 쪽이 이미 포기했으면 이벤트가 정리됐을 수 있습니다.
                }
            }

            if (window == IntPtr.Zero)
            {
                return;
            }

            try
            {
                while (DesktopNative.GetMessage(out DesktopNative.MSG message, IntPtr.Zero, 0, 0) > 0)
                {
                    DesktopNative.TranslateMessage(ref message);
                    DesktopNative.DispatchMessage(ref message);
                }
            }
            catch (Exception)
            {
                //== 메시지 루프가 예외로 끝나도 아래 정리는 합니다.
            }

            Cleanup(window);
        }

        private static void Cleanup(IntPtr window)
        {
            try
            {
                StopTrayRetry(window);
                _trayRetryCount = 0;
                RemoveTrayIcon(window);
                if (_hook != IntPtr.Zero)
                {
                    DesktopNative.UnhookWinEvent(_hook);
                    _hook = IntPtr.Zero;
                }

                if (_ownedIcon != IntPtr.Zero)
                {
                    DesktopNative.DestroyIcon(_ownedIcon);
                    _ownedIcon = IntPtr.Zero;
                }

                _currentIcon = IntPtr.Zero;
                _loadedIconPath = string.Empty;
                Interlocked.Exchange(ref _messageWindow, 0);

                //== 원래 프로시저로 되돌린 뒤 파괴해야 파괴 중 메시지가 정리된 관리 코드로 오지 않습니다.
                if (_previousWndProc != IntPtr.Zero)
                {
                    DesktopNative.SetWindowProc(window, _previousWndProc);
                    _previousWndProc = IntPtr.Zero;
                }

                DesktopNative.DestroyWindow(window);
            }
            catch (Exception)
            {
            }
        }

        #endregion

        #region Private Methods - Tray

        private static void SyncTray(IntPtr window)
        {
            bool wanted;
            string tooltip;
            string iconPath;
            lock (TrayLock)
            {
                wanted = _trayWanted;
                tooltip = _trayTooltip;
                iconPath = _trayIconPath;
            }

            if (!wanted)
            {
                StopTrayRetry(window);
                _trayRetryCount = 0;
                RemoveTrayIcon(window);
                return;
            }

            DesktopNative.NOTIFYICONDATA data = CreateIconData(window);
            data.uFlags = DesktopNative.NIF_MESSAGE | DesktopNative.NIF_ICON | DesktopNative.NIF_TIP;
            data.uCallbackMessage = WmAppTrayCallback;
            data.hIcon = ResolveIcon(iconPath);
            data.szTip = tooltip.Length > MaxTooltipLength ? tooltip.Substring(0, MaxTooltipLength) : tooltip;

            if (_trayAdded)
            {
                DesktopNative.Shell_NotifyIcon(DesktopNative.NIM_MODIFY, ref data);
                return;
            }

            _trayAdded = DesktopNative.Shell_NotifyIcon(DesktopNative.NIM_ADD, ref data);
            if (_trayAdded)
            {
                StopTrayRetry(window);
                _trayRetryCount = 0;
                DesktopTray.ReportIconFailed(false);
                return;
            }

            //== 실패하면 타이머로 다시 시도하고, 끝내 실패하면 메인 스레드에 알려 작업 표시줄 버튼을 다시 보이게 합니다.
            if (_trayRetryCount < MaxTrayRetries)
            {
                _trayRetryCount++;
                if (!_trayRetryTimerActive)
                {
                    _trayRetryTimerActive = DesktopNative.SetTimer(window, new UIntPtr(TrayRetryTimerId), TrayRetryIntervalMilliseconds, IntPtr.Zero) != UIntPtr.Zero;
                }

                return;
            }

            StopTrayRetry(window);
            DesktopTray.ReportIconFailed(true);
        }

        private static void StopTrayRetry(IntPtr window)
        {
            if (_trayRetryTimerActive)
            {
                DesktopNative.KillTimer(window, new UIntPtr(TrayRetryTimerId));
                _trayRetryTimerActive = false;
            }
        }

        private static void RemoveTrayIcon(IntPtr window)
        {
            if (!_trayAdded)
            {
                return;
            }

            DesktopNative.NOTIFYICONDATA data = CreateIconData(window);
            DesktopNative.Shell_NotifyIcon(DesktopNative.NIM_DELETE, ref data);
            _trayAdded = false;
        }

        private static DesktopNative.NOTIFYICONDATA CreateIconData(IntPtr window)
        {
            return new DesktopNative.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf(typeof(DesktopNative.NOTIFYICONDATA)),
                hWnd = window,
                uID = TrayIconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty,
            };
        }

        //== 지정한 .ico 파일, 없거나 실패하면 유니티 창 클래스 아이콘(실행 파일 아이콘), 그것도 없으면 Windows 기본 앱 아이콘.
        private static IntPtr ResolveIcon(string iconPath)
        {
            if (_currentIcon != IntPtr.Zero && iconPath == _loadedIconPath)
            {
                return _currentIcon;
            }

            if (_ownedIcon != IntPtr.Zero)
            {
                DesktopNative.DestroyIcon(_ownedIcon);
                _ownedIcon = IntPtr.Zero;
            }

            _loadedIconPath = iconPath;
            if (!string.IsNullOrEmpty(iconPath))
            {
                int width = DesktopNative.GetSystemMetrics(DesktopNative.SM_CXSMICON);
                int height = DesktopNative.GetSystemMetrics(DesktopNative.SM_CYSMICON);
                _ownedIcon = DesktopNative.LoadImage(IntPtr.Zero, iconPath, DesktopNative.IMAGE_ICON, width, height, DesktopNative.LR_LOADFROMFILE);
                if (_ownedIcon != IntPtr.Zero)
                {
                    _currentIcon = _ownedIcon;
                    return _currentIcon;
                }
            }

            IntPtr main = new IntPtr(Interlocked.Read(ref _mainWindow));
            IntPtr icon = main != IntPtr.Zero ? DesktopNative.GetClassIcon(main) : IntPtr.Zero;
            if (icon == IntPtr.Zero)
            {
                icon = DesktopNative.LoadIcon(IntPtr.Zero, new IntPtr(DesktopNative.IDI_APPLICATION));
            }

            //== 창 클래스 아이콘과 시스템 아이콘은 공유 핸들이라 지우지 않습니다. 유니티 창을 아직 모르면 기본 아이콘을 쓰되 기억하지 않아, 다음 갱신 때 실행 파일 아이콘으로 바뀝니다.
            _currentIcon = main != IntPtr.Zero ? icon : IntPtr.Zero;
            return icon;
        }

        private static void ShowMenu(IntPtr window)
        {
            DesktopTrayMenuSnapshot snapshot = Volatile.Read(ref _menu);
            if (snapshot == null || snapshot.Entries.Length == 0)
            {
                return;
            }

            IntPtr menu = BuildMenu(snapshot.Entries);
            if (menu == IntPtr.Zero)
            {
                return;
            }

            try
            {
                DesktopNative.GetCursorPos(out DesktopNative.POINT point);

                //== 메뉴 밖을 누르면 닫히도록 먼저 전경 창이 되고, 닫힌 뒤 WM_NULL 을 보내 다음 클릭이 먹히는 문제를 막습니다(Windows 문서의 알려진 처리).
                DesktopNative.SetForegroundWindow(window);
                int command = DesktopNative.TrackPopupMenu(menu, DesktopNative.TPM_RETURNCMD | DesktopNative.TPM_NONOTIFY | DesktopNative.TPM_RIGHTBUTTON, point.x, point.y, 0, window, IntPtr.Zero);
                DesktopNative.PostMessage(window, DesktopNative.WM_NULL, IntPtr.Zero, IntPtr.Zero);
                if (command > 0)
                {
                    DesktopTray.PostCommand(command);
                }
            }
            finally
            {
                //== 하위 메뉴도 함께 파괴됩니다.
                DesktopNative.DestroyMenu(menu);
            }
        }

        private static IntPtr BuildMenu(DesktopTrayMenuEntry[] entries)
        {
            IntPtr menu = DesktopNative.CreatePopupMenu();
            if (menu == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            for (int i = 0; i < entries.Length; i++)
            {
                DesktopTrayMenuEntry entry = entries[i];
                if (entry.IsSeparator)
                {
                    DesktopNative.AppendMenu(menu, DesktopNative.MF_SEPARATOR, IntPtr.Zero, null);
                    continue;
                }

                uint flags = (entry.IsChecked ? DesktopNative.MF_CHECKED : 0) | (entry.IsEnabled ? 0 : DesktopNative.MF_GRAYED);
                if (entry.Children != null)
                {
                    IntPtr submenu = BuildMenu(entry.Children);
                    if (submenu != IntPtr.Zero)
                    {
                        DesktopNative.AppendMenu(menu, DesktopNative.MF_POPUP | flags, submenu, entry.Label);
                    }

                    continue;
                }

                DesktopNative.AppendMenu(menu, DesktopNative.MF_STRING | flags, new IntPtr(entry.Id), entry.Label);
            }

            return menu;
        }

        #endregion

        #region Native Callbacks

        [MonoPInvokeCallback(typeof(DesktopNative.WndProc))]
        private static IntPtr OnWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (msg)
                {
                    case WmAppQuit:
                        DesktopNative.PostQuitMessage(0);
                        return IntPtr.Zero;

                    case WmAppSyncTray:
                        SyncTray(hWnd);
                        return IntPtr.Zero;

                    case DesktopNative.WM_TIMER:
                        if (wParam.ToInt64() == TrayRetryTimerId)
                        {
                            SyncTray(hWnd);
                            return IntPtr.Zero;
                        }

                        break;

                    case WmAppTrayCallback:
                        //== 기본(버전 0) 알림에서는 lParam 이 마우스 메시지 그 자체입니다.
                        int mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
                        if (mouseMessage == DesktopNative.WM_LBUTTONUP)
                        {
                            DesktopTray.PostLeftClick();
                        }
                        else if (mouseMessage == DesktopNative.WM_RBUTTONUP)
                        {
                            ShowMenu(hWnd);
                        }

                        return IntPtr.Zero;

                    case DesktopNative.WM_CLOSE:
                        //== 일부 런처(Steam 등)는 종료 때 프로세스의 모든 창에 WM_CLOSE 를 보냅니다. 이 창만 닫히면 트레이가 사라지므로 무시하고, 종료는 유니티 쪽 정리에 맡깁니다.
                        return IntPtr.Zero;

                    case DesktopNative.WM_DESTROY:
                        DesktopNative.PostQuitMessage(0);
                        break;

                    case DesktopNative.WM_DISPLAYCHANGE:
                    case DesktopNative.WM_DPICHANGED:
                        Interlocked.Increment(ref _displayChangeCount);
                        break;

                    case DesktopNative.WM_SETTINGCHANGE:
                        if (wParam.ToInt64() == SpiSetWorkArea)
                        {
                            Interlocked.Increment(ref _displayChangeCount);
                        }

                        break;

                    default:
                        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
                        {
                            //== 탐색기가 다시 시작되면 등록된 아이콘이 모두 사라집니다. 다시 등록합니다.
                            _trayAdded = false;
                            _trayRetryCount = 0;
                            SyncTray(hWnd);
                            Interlocked.Increment(ref _displayChangeCount);
                            return IntPtr.Zero;
                        }

                        break;
                }
            }
            catch
            {
                //== 네이티브 콜백에서 예외가 빠져나가면 IL2CPP 에서 프로세스가 끝납니다.
            }

            return _previousWndProc != IntPtr.Zero ? DesktopNative.CallWindowProc(_previousWndProc, hWnd, msg, wParam, lParam) : DesktopNative.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        //== 다른 앱 창이 전경으로 올 때마다 맨 위를 다시 주장합니다. 일부 앱(전체 화면 전환, 작업 표시줄 클릭)은 맨 위 창의 순서를 흔들어 펫이 가려집니다.
        //== 유니티 창을 가진 메인 스레드가 바빠도 이 스레드가 멈추지 않게 SWP_ASYNCWINDOWPOS 를 씁니다.
        [MonoPInvokeCallback(typeof(DesktopNative.WinEventProc))]
        private static void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            try
            {
                if (Volatile.Read(ref _keepTopmost) == 0)
                {
                    return;
                }

                IntPtr main = new IntPtr(Interlocked.Read(ref _mainWindow));
                if (main == IntPtr.Zero || hWnd == main)
                {
                    return;
                }

                DesktopNative.SetWindowPos(main, DesktopNative.HWND_TOPMOST, 0, 0, 0, 0, DesktopNative.SWP_NOMOVE | DesktopNative.SWP_NOSIZE | DesktopNative.SWP_NOACTIVATE | DesktopNative.SWP_ASYNCWINDOWPOS);
            }
            catch
            {
            }
        }

        #endregion
    }
}
#endif
