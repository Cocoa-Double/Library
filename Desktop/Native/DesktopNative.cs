#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using System.Text;

using AOT;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 데스크톱 창 제어에 쓰는 Win32 함수와 상수, 구조체 선언입니다. Windows 플레이어(에디터 제외)에서만 컴파일됩니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// IL2CPP 와 64 비트에서 안전하도록 다음을 지킵니다.
    /// 창 스타일은 64 비트에서 GetWindowLongPtrW / SetWindowLongPtrW, 32 비트에서 GetWindowLongW / SetWindowLongW 로 나눠 부릅니다(64 비트 user32 에는 GetWindowLongPtr 가 따로 있고, 32 비트에는 없습니다).
    /// 문자열을 쓰는 함수는 모두 CharSet.Unicode 로 W 버전을 부르고, 구조체 크기(cbSize)는 Marshal.SizeOf 로 채웁니다.
    /// 네이티브가 부르는 콜백(EnumWindows, EnumDisplayMonitors, WndProc, WinEvent)은 정적 메서드에 [MonoPInvokeCallback] 을 붙이고, 대리자는 정적 필드에 붙잡아 GC 가 수거하지 않게 합니다.
    /// </para>
    /// <para>
    /// 콜백 안에서는 유니티 API 를 쓰지 않고, 예외가 네이티브로 빠져나가지 않게 모두 잡습니다(IL2CPP 에서는 프로세스가 죽습니다).
    /// </para>
    /// </remarks>
    internal static class DesktopNative
    {
        #region Constants - Window Styles

        internal const int GWL_STYLE = -16;
        internal const int GWL_EXSTYLE = -20;
        internal const int GWLP_WNDPROC = -4;

        internal const long WS_POPUP = 0x80000000L;
        internal const long WS_VISIBLE = 0x10000000L;

        //== 레이어드 창. DWM 이 알파로 합성하고, 창 전체 불투명도(SetLayeredWindowAttributes)를 쓸 수 있습니다.
        internal const long WS_EX_LAYERED = 0x00080000L;

        //== 마우스 입력을 받지 않고 뒤쪽 창으로 흘려보냅니다. 레이어드 창에서만 클릭 통과가 됩니다.
        internal const long WS_EX_TRANSPARENT = 0x00000020L;

        //== 작업 표시줄과 Alt+Tab 목록에서 뺍니다. 바꾼 뒤 창을 숨겼다 다시 보여야 셸이 반영합니다.
        internal const long WS_EX_TOOLWINDOW = 0x00000080L;

        internal const long WS_EX_APPWINDOW = 0x00040000L;

        #endregion

        #region Constants - SetWindowPos

        internal const uint SWP_NOSIZE = 0x0001;
        internal const uint SWP_NOMOVE = 0x0002;
        internal const uint SWP_NOZORDER = 0x0004;
        internal const uint SWP_NOACTIVATE = 0x0010;
        internal const uint SWP_FRAMECHANGED = 0x0020;
        internal const uint SWP_SHOWWINDOW = 0x0040;

        //== 다른 스레드가 가진 창에 걸 때 그 스레드를 기다리지 않습니다(유니티 메인 스레드가 멈춰 있어도 훅 스레드가 같이 멈추지 않게).
        internal const uint SWP_ASYNCWINDOWPOS = 0x4000;

        internal static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        internal static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        internal const uint GA_ROOT = 2;

        internal const int SW_HIDE = 0;
        internal const int SW_SHOWNA = 8;
        internal const int SW_SHOW = 5;
        internal const int SW_RESTORE = 9;

        internal const uint LWA_ALPHA = 0x2;

        #endregion

        #region Constants - Monitor, Input

        internal const uint MONITOR_DEFAULTTONEAREST = 2;
        internal const uint MONITORINFOF_PRIMARY = 1;
        internal const int MDT_EFFECTIVE_DPI = 0;

        internal const int SM_XVIRTUALSCREEN = 76;
        internal const int SM_YVIRTUALSCREEN = 77;
        internal const int SM_CXVIRTUALSCREEN = 78;
        internal const int SM_CYVIRTUALSCREEN = 79;
        internal const int SM_SWAPBUTTON = 23;
        internal const int SM_CXSMICON = 49;
        internal const int SM_CYSMICON = 50;

        internal const int VK_LBUTTON = 0x01;
        internal const int VK_RBUTTON = 0x02;

        #endregion

        #region Constants - DWM

        internal const uint DWM_BB_ENABLE = 0x1;
        internal const uint DWM_BB_BLURREGION = 0x2;

        #endregion

        #region Constants - Messages, Tray, Menu

        internal const uint WM_NULL = 0x0000;
        internal const uint WM_DESTROY = 0x0002;
        internal const uint WM_CLOSE = 0x0010;
        internal const uint WM_SETTINGCHANGE = 0x001A;
        internal const uint WM_DISPLAYCHANGE = 0x007E;
        internal const uint WM_DPICHANGED = 0x02E0;
        internal const uint WM_TIMER = 0x0113;
        internal const uint WM_APP = 0x8000;
        internal const int WM_LBUTTONUP = 0x0202;
        internal const int WM_RBUTTONUP = 0x0205;

        internal const uint NIM_ADD = 0;
        internal const uint NIM_MODIFY = 1;
        internal const uint NIM_DELETE = 2;
        internal const uint NIF_MESSAGE = 0x1;
        internal const uint NIF_ICON = 0x2;
        internal const uint NIF_TIP = 0x4;

        internal const uint MF_STRING = 0x0000;
        internal const uint MF_GRAYED = 0x0001;
        internal const uint MF_CHECKED = 0x0008;
        internal const uint MF_POPUP = 0x0010;
        internal const uint MF_SEPARATOR = 0x0800;

        internal const uint TPM_RIGHTBUTTON = 0x0002;
        internal const uint TPM_NONOTIFY = 0x0080;
        internal const uint TPM_RETURNCMD = 0x0100;

        internal const uint IMAGE_ICON = 1;
        internal const uint LR_LOADFROMFILE = 0x0010;
        internal const uint LR_DEFAULTSIZE = 0x0040;
        internal const int IDI_APPLICATION = 32512;
        internal const int GCLP_HICONSM = -34;
        internal const int GCLP_HICON = -14;

        internal const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        internal const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        internal const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

        #endregion

        #region Constants - Registry

        internal static readonly IntPtr HKEY_CURRENT_USER = new IntPtr(unchecked((int)0x80000001));
        internal const int KEY_READ = 0x20019;
        internal const int KEY_WRITE = 0x20006;
        internal const int REG_SZ = 1;
        internal const int ERROR_SUCCESS = 0;
        internal const int ERROR_FILE_NOT_FOUND = 2;

        #endregion

        #region Structs

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        //== MONITORINFOEXW. szDevice 는 "\\.\DISPLAY1" 같은 장치 이름으로, 모니터 배치 키에 씁니다.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        //== DWM_BLURBEHIND. BOOL 은 4 바이트라 bool 을 UnmanagedType.Bool 로 맞춥니다.
        [StructLayout(LayoutKind.Sequential)]
        internal struct DWM_BLURBEHIND
        {
            public uint dwFlags;

            [MarshalAs(UnmanagedType.Bool)]
            public bool fEnable;

            public IntPtr hRgnBlur;

            [MarshalAs(UnmanagedType.Bool)]
            public bool fTransitionOnMaximized;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        //== NOTIFYICONDATAW(Vista 이상 전체 크기). cbSize 에 Marshal.SizeOf 를 넣으면 셸이 버전을 알아봅니다. guidItem(GUID 16 바이트)은 uint 네 개로 둡니다. long 두 개로 두면 x86 에서 8 바이트 정렬 때문에 앞에 4 바이트가 끼어 크기가 셸이 기대하는 값(x86 956, x64 976)과 달라집니다.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;

            public uint dwState;
            public uint dwStateMask;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;

            public uint uTimeoutOrVersion;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;

            public uint dwInfoFlags;
            public uint guidData1;
            public uint guidData2;
            public uint guidData3;
            public uint guidData4;
            public IntPtr hBalloonIcon;
        }

        #endregion

        #region Delegates

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcClip, IntPtr dwData);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        #endregion

        #region user32 - Window

        [DllImport("user32.dll")]
        internal static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        internal static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        internal static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(POINT point);

        //== GA_ROOT(2): 자식 창에서 최상위 창까지 올라갑니다.
        [DllImport("user32.dll")]
        internal static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);

        [DllImport("user32.dll")]
        internal static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong32(IntPtr hWnd, int index);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong32(IntPtr hWnd, int index, int value);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
        private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "GetClassLongW")]
        private static extern uint GetClassLong32(IntPtr hWnd, int index);

        #endregion

        #region user32 - Monitor, Input

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
        internal static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

        [DllImport("user32.dll")]
        internal static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("user32.dll")]
        internal static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        internal static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("Shcore.dll")]
        internal static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        #endregion

        #region user32 - Message Window, Menu, Tray

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
        internal static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        internal static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "GetMessageW")]
        internal static extern int GetMessage(out MSG msg, IntPtr hWnd, uint filterMin, uint filterMax);

        [DllImport("user32.dll")]
        internal static extern bool TranslateMessage(ref MSG msg);

        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
        internal static extern IntPtr DispatchMessage(ref MSG msg);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        internal static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern void PostQuitMessage(int exitCode);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        internal static extern IntPtr CallWindowProc(IntPtr previous, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
        internal static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        //== 탐색기가 다시 시작되면 모든 창에 이 이름의 메시지가 방송됩니다. 받으면 트레이 아이콘을 다시 등록해야 합니다.
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
        internal static extern uint RegisterWindowMessage(string name);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr idEvent, uint elapse, IntPtr timerProc);

        [DllImport("user32.dll")]
        internal static extern bool KillTimer(IntPtr hWnd, UIntPtr idEvent);

        [DllImport("user32.dll")]
        internal static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
        internal static extern bool AppendMenu(IntPtr hMenu, uint flags, IntPtr idNewItem, string text);

        [DllImport("user32.dll")]
        internal static extern int TrackPopupMenu(IntPtr hMenu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);

        [DllImport("user32.dll")]
        internal static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll", EntryPoint = "LoadIconW")]
        internal static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LoadImageW")]
        internal static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "Shell_NotifyIconW")]
        internal static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc callback, uint idProcess, uint idThread, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        #endregion

        #region gdi32, dwmapi, kernel32

        [DllImport("gdi32.dll")]
        internal static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr handle);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmEnableBlurBehindWindow(IntPtr hWnd, ref DWM_BLURBEHIND blurBehind);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS margins);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);

        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentProcessId();

        //== hModule 에 IntPtr.Zero 를 넘기면 이 실행 파일의 절대 경로를 줍니다. IL2CPP 에서 Process.MainModule 은 예외를 던져 이쪽을 씁니다.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetModuleFileNameW")]
        internal static extern int GetModuleFileName(IntPtr module, StringBuilder buffer, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
        internal static extern IntPtr GetModuleHandle(string moduleName);

        #endregion

        #region advapi32 - Registry

        //== .NET Standard 의 Microsoft.Win32.Registry 는 별도 어셈블리라 IL2CPP 빌드에 없을 수 있어 advapi32 를 직접 부릅니다.
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegCreateKeyExW")]
        internal static extern int RegCreateKeyEx(IntPtr key, string subKey, int reserved, string className, int options, int samDesired, IntPtr securityAttributes, out IntPtr result, out int disposition);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegOpenKeyExW")]
        internal static extern int RegOpenKeyEx(IntPtr key, string subKey, int options, int samDesired, out IntPtr result);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegSetValueExW")]
        internal static extern int RegSetValueEx(IntPtr key, string valueName, int reserved, int type, string data, int dataBytes);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegQueryValueExW")]
        internal static extern int RegQueryValueEx(IntPtr key, string valueName, IntPtr reserved, out int type, IntPtr data, ref int dataBytes);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegDeleteValueW")]
        internal static extern int RegDeleteValue(IntPtr key, string valueName);

        [DllImport("advapi32.dll")]
        internal static extern int RegCloseKey(IntPtr key);

        #endregion

        #region Helpers - Window Long

        //== 창 스타일(GWL_STYLE, GWL_EXSTYLE) 전용. 스타일은 32 비트 값이라 64 비트에서 부호 확장된 상위 비트를 지워 비교가 어긋나지 않게 합니다.
        internal static long GetWindowLong(IntPtr hWnd, int index)
        {
            long value = IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, index).ToInt64() : GetWindowLong32(hWnd, index);
            return value & 0xFFFFFFFFL;
        }

        internal static void SetWindowLong(IntPtr hWnd, int index, long value)
        {
            if (IntPtr.Size == 8)
            {
                SetWindowLongPtr64(hWnd, index, new IntPtr(value));
            }
            else
            {
                SetWindowLong32(hWnd, index, unchecked((int)value));
            }
        }

        internal static IntPtr SetWindowProc(IntPtr hWnd, IntPtr procedure)
        {
            return IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, GWLP_WNDPROC, procedure) : new IntPtr(SetWindowLong32(hWnd, GWLP_WNDPROC, procedure.ToInt32()));
        }

        //== 창 클래스에 등록된 아이콘(작은 것 먼저). 유니티는 Player Settings 의 아이콘을 여기에 넣습니다.
        internal static IntPtr GetClassIcon(IntPtr hWnd)
        {
            IntPtr icon = IntPtr.Size == 8 ? GetClassLongPtr64(hWnd, GCLP_HICONSM) : new IntPtr(GetClassLong32(hWnd, GCLP_HICONSM));
            if (icon != IntPtr.Zero)
            {
                return icon;
            }

            return IntPtr.Size == 8 ? GetClassLongPtr64(hWnd, GCLP_HICON) : new IntPtr(GetClassLong32(hWnd, GCLP_HICON));
        }

        internal static RECT GetVirtualScreen()
        {
            int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            return new RECT { left = x, top = y, right = x + GetSystemMetrics(SM_CXVIRTUALSCREEN), bottom = y + GetSystemMetrics(SM_CYVIRTUALSCREEN) };
        }

        //== 왼쪽·오른쪽 버튼을 바꾼 사용자도 "주 버튼" 이 눌렸는지 봅니다.
        internal static bool IsPrimaryButtonDown()
        {
            int key = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON;
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        internal static string GetExecutablePath()
        {
            StringBuilder buffer = new StringBuilder(1024);
            int length = GetModuleFileName(IntPtr.Zero, buffer, buffer.Capacity);
            return length > 0 ? buffer.ToString(0, length) : string.Empty;
        }

        #endregion

        #region Helpers - Main Window

        private const string UnityWindowClass = "UnityWndClass";

        //== EnumWindows 콜백이 쓰는 상태. 콜백은 정적이어야 하므로(IL2CPP) 정적 필드로 넘깁니다. 메인 스레드에서만 부릅니다.
        private static uint _enumProcessId;
        private static IntPtr _enumUnityWindow;
        private static IntPtr _enumAnyWindow;
        private static readonly StringBuilder EnumClassBuffer = new StringBuilder(256);
        private static readonly EnumWindowsProc EnumCallback = OnEnumWindow;

        /// <summary>
        /// 이 프로세스의 유니티 플레이어 창. 활성 창이 있으면 그것을, 없으면 이 프로세스의 창 중 클래스 이름이 UnityWndClass 인 것을, 그것도 없으면 보이는 첫 창을 돌려줍니다.
        /// </summary>
        /// <remarks>시작 직후에는 WS_VISIBLE 이 아직 없을 수 있어 클래스 이름으로 먼저 찾습니다. 유니티 버전이 바뀌어 클래스 이름이 달라져도 보이는 창으로 물러섭니다.</remarks>
        internal static IntPtr FindMainWindow()
        {
            IntPtr active = GetActiveWindow();
            if (active != IntPtr.Zero)
            {
                GetWindowThreadProcessId(active, out uint activeProcess);
                if (activeProcess == GetCurrentProcessId())
                {
                    return active;
                }
            }

            _enumProcessId = GetCurrentProcessId();
            _enumUnityWindow = IntPtr.Zero;
            _enumAnyWindow = IntPtr.Zero;
            EnumWindows(EnumCallback, IntPtr.Zero);
            return _enumUnityWindow != IntPtr.Zero ? _enumUnityWindow : _enumAnyWindow;
        }

        [MonoPInvokeCallback(typeof(EnumWindowsProc))]
        private static bool OnEnumWindow(IntPtr hWnd, IntPtr lParam)
        {
            try
            {
                GetWindowThreadProcessId(hWnd, out uint processId);
                if (processId != _enumProcessId)
                {
                    return true;
                }

                EnumClassBuffer.Length = 0;
                if (GetClassName(hWnd, EnumClassBuffer, EnumClassBuffer.Capacity) > 0 && EnumClassBuffer.ToString() == UnityWindowClass)
                {
                    _enumUnityWindow = hWnd;
                    return false;
                }

                if (_enumAnyWindow == IntPtr.Zero && IsWindowVisible(hWnd))
                {
                    _enumAnyWindow = hWnd;
                }
            }
            catch
            {
                //== 네이티브 콜백에서 예외가 빠져나가면 안 됩니다.
            }

            return true;
        }

        #endregion
    }
}
#endif
