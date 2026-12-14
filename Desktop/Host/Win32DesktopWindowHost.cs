#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using AOT;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// Windows 플레이어 창을 Win32 로 다루는 호스트.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 투명 처리 조합은 사내 프로젝트(wpc)에서 검증한 것을 따릅니다.
    /// 1) GWL_STYLE 을 WS_POPUP | WS_VISIBLE 로 바꿔 테두리와 제목 표시줄을 없앱니다.
    /// 2) DWM 에 클라이언트 전체를 알파 합성하라고 알립니다(BlurBehind 빈 영역 또는 ExtendFrame -1).
    /// 3) WS_EX_LAYERED 를 켜고 SetLayeredWindowAttributes(LWA_ALPHA) 로 창 불투명도를 씁니다. 클릭 통과(WS_EX_TRANSPARENT)는 레이어드 창에서만 동작합니다.
    /// 4) SetWindowPos(SWP_FRAMECHANGED) 로 바뀐 스타일을 반영하면서 맨 위 여부를 함께 정합니다.
    /// </para>
    /// <para>
    /// DWM 은 다음 경우 창을 다시 합성하면서 투명 처리를 잃을 수 있어, Poll 이 true 를 돌려주면 DesktopWindow 가 강제로 다시 적용합니다.
    /// 창 핸들을 새로 찾았을 때, 최소화에서 복원됐을 때, DWM 합성이 꺼졌다 다시 켜졌을 때(원격 데스크톱, 일부 전체 화면 앱).
    /// </para>
    /// <para>
    /// 확장 스타일은 쓰기 전에 지금 값을 읽어 다를 때만 씁니다. 같은 값을 다시 써도 DWM 이 창을 다시 합성해 깜빡일 수 있습니다.
    /// </para>
    /// </remarks>
    internal sealed class Win32DesktopWindowHost : IDesktopWindowHost
    {
        #region Constants

        //== DwmIsCompositionEnabled 를 매 프레임 부를 필요는 없어 이 간격으로만 확인합니다.
        private const float CompositionPollInterval = 0.25f;

        #endregion

        #region Static Fields - Monitor Enumeration

        //== EnumDisplayMonitors 콜백은 정적이어야 해(IL2CPP) 결과를 정적 목록으로 넘깁니다. 메인 스레드에서만 씁니다.
        private static readonly List<IntPtr> EnumMonitorHandles = new List<IntPtr>();
        private static readonly DesktopNative.MonitorEnumProc MonitorCallback = OnEnumMonitor;

        #endregion

        #region Fields

        private IntPtr _hwnd;
        private bool _wasMinimized;
        private bool _compositionEnabled = true;
        private float _nextCompositionPoll;
        private bool _reacquired;

        //== 마지막으로 적용한 모양. 바뀐 항목만 다시 쓰는 데 씁니다.
        private DesktopWindowStyle _applied;
        private bool _hasApplied;

        #endregion

        #region Properties

        public bool IsNative
        {
            get { return true; }
        }

        public bool IsValid
        {
            get { return Handle != IntPtr.Zero; }
        }

        public bool IsMinimized
        {
            get
            {
                IntPtr hwnd = Handle;
                return hwnd != IntPtr.Zero && DesktopNative.IsIconic(hwnd);
            }
        }

        public int DisplayChangeCount
        {
            get { return DesktopMessageThread.DisplayChangeCount; }
        }

        public bool IsPrimaryButtonDown
        {
            //== GetAsyncKeyState 는 창이 입력을 받지 않아도(클릭 통과 중, 비활성) 실제 버튼 상태를 줍니다.
            get { return DesktopNative.IsPrimaryButtonDown(); }
        }

        //== 핸들이 무효해지면(창 재생성, 해상도 변경 등) 다시 찾습니다. 다시 찾았으면 다음 Poll 이 재적용을 요청합니다.
        private IntPtr Handle
        {
            get
            {
                if (_hwnd != IntPtr.Zero && DesktopNative.IsWindow(_hwnd))
                {
                    return _hwnd;
                }

                IntPtr found = DesktopNative.FindMainWindow();
                if (found != IntPtr.Zero && found != _hwnd)
                {
                    _hwnd = found;
                    _reacquired = true;
                    _hasApplied = false;
                    DesktopMessageThread.SetMainWindow(found);
                }

                return _hwnd;
            }
        }

        #endregion

        #region Public Methods

        public bool Poll(float now)
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            bool needsReapply = _reacquired;
            _reacquired = false;

            //== 최소화에서 돌아오면 DWM 이 창을 새로 합성하며 투명이 풀리는 경우가 있습니다.
            bool minimized = DesktopNative.IsIconic(hwnd);
            if (_wasMinimized && !minimized)
            {
                needsReapply = true;
            }

            _wasMinimized = minimized;

            if (now >= _nextCompositionPoll)
            {
                _nextCompositionPoll = now + CompositionPollInterval;
                bool enabled = true;
                try
                {
                    DesktopNative.DwmIsCompositionEnabled(out enabled);
                }
                catch (Exception)
                {
                    enabled = true;
                }

                if (enabled && !_compositionEnabled)
                {
                    needsReapply = true;
                }

                _compositionEnabled = enabled;
            }

            return needsReapply;
        }

        public bool TryGetWindowRect(out RectInt rect)
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero || !DesktopNative.GetWindowRect(hwnd, out DesktopNative.RECT native))
            {
                rect = default;
                return false;
            }

            rect = new RectInt(native.left, native.top, native.right - native.left, native.bottom - native.top);
            return true;
        }

        public bool TryGetClientOrigin(out Vector2Int origin)
        {
            IntPtr hwnd = Handle;
            DesktopNative.POINT point = default;
            if (hwnd == IntPtr.Zero || !DesktopNative.ClientToScreen(hwnd, ref point))
            {
                origin = default;
                return false;
            }

            origin = new Vector2Int(point.x, point.y);
            return true;
        }

        public void SetWindowRect(RectInt rect, bool resize)
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            uint flags = DesktopNative.SWP_NOZORDER | DesktopNative.SWP_NOACTIVATE;
            if (!resize)
            {
                flags |= DesktopNative.SWP_NOSIZE;
            }

            DesktopNative.SetWindowPos(hwnd, IntPtr.Zero, rect.x, rect.y, rect.width, rect.height, flags);
        }

        public bool TryGetCursor(out Vector2Int position)
        {
            if (!DesktopNative.GetCursorPos(out DesktopNative.POINT point))
            {
                position = default;
                return false;
            }

            position = new Vector2Int(point.x, point.y);
            return true;
        }

        public bool IsWindowUnderCursor(Vector2Int cursor)
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            //== WindowFromPoint 는 WS_EX_TRANSPARENT 창을 건너뜁니다. 클릭 통과 중이면 이 창 대신 뒤 창이 나오므로, 그때는 이 창의 사각형 안인지와 위를 덮은 창이 없는지로 판단할 수 없어 사각형만 봅니다.
            long exStyle = DesktopNative.GetWindowLong(hwnd, DesktopNative.GWL_EXSTYLE);
            if ((exStyle & DesktopNative.WS_EX_TRANSPARENT) != 0)
            {
                return TryGetWindowRect(out RectInt rect) && rect.Contains(cursor);
            }

            IntPtr under = DesktopNative.WindowFromPoint(new DesktopNative.POINT { x = cursor.x, y = cursor.y });
            return under != IntPtr.Zero && (under == hwnd || DesktopNative.GetAncestor(under, DesktopNative.GA_ROOT) == hwnd);
        }

        public void GetMonitors(List<DesktopMonitor> result)
        {
            result.Clear();
            EnumMonitorHandles.Clear();
            DesktopNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, MonitorCallback, IntPtr.Zero);

            for (int i = 0; i < EnumMonitorHandles.Count; i++)
            {
                IntPtr monitor = EnumMonitorHandles[i];
                DesktopNative.MONITORINFOEX info = new DesktopNative.MONITORINFOEX();
                info.cbSize = Marshal.SizeOf(typeof(DesktopNative.MONITORINFOEX));
                if (!DesktopNative.GetMonitorInfo(monitor, ref info))
                {
                    continue;
                }

                DesktopMonitor entry = new DesktopMonitor(info.szDevice, ToRect(info.rcMonitor), ToRect(info.rcWork), GetDpi(monitor), (info.dwFlags & DesktopNative.MONITORINFOF_PRIMARY) != 0);

                //== 주 모니터를 맨 앞에 둡니다.
                if (entry.IsPrimary)
                {
                    result.Insert(0, entry);
                }
                else
                {
                    result.Add(entry);
                }
            }

            EnumMonitorHandles.Clear();
        }

        public void ApplyStyle(DesktopWindowStyle style, bool force)
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (!_hasApplied)
            {
                force = true;
            }

            //== 1) 테두리 제거. 유니티가 해상도 변경 때 스타일을 되돌리기도 해 강제 적용 때는 늘 다시 씁니다.
            long styleBits = DesktopNative.WS_POPUP | DesktopNative.WS_VISIBLE;
            if (force || DesktopNative.GetWindowLong(hwnd, DesktopNative.GWL_STYLE) != styleBits)
            {
                DesktopNative.SetWindowLong(hwnd, DesktopNative.GWL_STYLE, styleBits);
            }

            //== 2) 확장 스타일. 클릭 통과 비트는 SetClickThrough 가 관리하므로 지금 값을 유지합니다.
            long exStyle = DesktopNative.GetWindowLong(hwnd, DesktopNative.GWL_EXSTYLE);
            bool wasLayered = (exStyle & DesktopNative.WS_EX_LAYERED) != 0;
            bool wasHidden = (exStyle & DesktopNative.WS_EX_TOOLWINDOW) != 0;

            long desired = exStyle | DesktopNative.WS_EX_LAYERED;
            if (style.HideFromTaskbar)
            {
                desired = (desired | DesktopNative.WS_EX_TOOLWINDOW) & ~DesktopNative.WS_EX_APPWINDOW;
            }
            else
            {
                desired &= ~DesktopNative.WS_EX_TOOLWINDOW;
            }

            if (desired != exStyle)
            {
                if (wasHidden != style.HideFromTaskbar)
                {
                    //== 작업 표시줄은 창이 보이는 순간의 스타일로 버튼을 만들어, 숨겼다가 다시 보여야 반영됩니다. 보일 때 포커스는 뺏지 않습니다.
                    DesktopNative.ShowWindow(hwnd, DesktopNative.SW_HIDE);
                    DesktopNative.SetWindowLong(hwnd, DesktopNative.GWL_EXSTYLE, desired);
                    DesktopNative.ShowWindow(hwnd, DesktopNative.SW_SHOWNA);
                }
                else
                {
                    DesktopNative.SetWindowLong(hwnd, DesktopNative.GWL_EXSTYLE, desired);
                }
            }

            //== 3) DWM 알파 합성.
            if (force || style.TransparencyMethod != _applied.TransparencyMethod)
            {
                ApplyTransparency(hwnd, style.TransparencyMethod);
            }

            //== 4) 창 불투명도. 레이어드를 방금 켰으면 알파가 정해지지 않은 상태라(창이 보이지 않을 수 있음) 반드시 씁니다.
            if (force || !wasLayered || !Mathf.Approximately(style.Opacity, _applied.Opacity))
            {
                byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp(style.Opacity, DesktopWindowSettings.MinOpacity, 1f) * 255f);
                DesktopNative.SetLayeredWindowAttributes(hwnd, 0, alpha, DesktopNative.LWA_ALPHA);
            }

            //== 5) 맨 위 여부와 프레임 갱신. 스타일을 바꾼 뒤 SWP_FRAMECHANGED 가 있어야 비클라이언트 영역이 다시 계산됩니다.
            if (force || style.AlwaysOnTop != _applied.AlwaysOnTop || desired != exStyle)
            {
                IntPtr insertAfter = style.AlwaysOnTop ? DesktopNative.HWND_TOPMOST : DesktopNative.HWND_NOTOPMOST;
                DesktopNative.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, DesktopNative.SWP_NOMOVE | DesktopNative.SWP_NOSIZE | DesktopNative.SWP_NOACTIVATE | DesktopNative.SWP_FRAMECHANGED);
            }

            DesktopMessageThread.SetKeepTopmost(style.AlwaysOnTop);
            _applied = style;
            _hasApplied = true;
        }

        public void SetClickThrough(bool clickThrough)
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            long exStyle = DesktopNative.GetWindowLong(hwnd, DesktopNative.GWL_EXSTYLE);

            //== WS_EX_TRANSPARENT 만 켜고 끕니다. LAYERED 를 같이 끄면 투명 처리가 풀립니다.
            long desired = clickThrough ? exStyle | DesktopNative.WS_EX_TRANSPARENT | DesktopNative.WS_EX_LAYERED : exStyle & ~DesktopNative.WS_EX_TRANSPARENT;
            if (desired != exStyle)
            {
                DesktopNative.SetWindowLong(hwnd, DesktopNative.GWL_EXSTYLE, desired);
            }
        }

        public void Focus()
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (DesktopNative.IsIconic(hwnd))
            {
                DesktopNative.ShowWindow(hwnd, DesktopNative.SW_RESTORE);
            }

            DesktopNative.SetForegroundWindow(hwnd);
        }

        public void Dispose()
        {
        }

        #endregion

        #region Private Methods

        private static void ApplyTransparency(IntPtr hwnd, DesktopTransparencyMethod method)
        {
            try
            {
                if (method == DesktopTransparencyMethod.ExtendFrame)
                {
                    DesktopNative.MARGINS margins = new DesktopNative.MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                    DesktopNative.DwmExtendFrameIntoClientArea(hwnd, ref margins);
                    return;
                }

                //== 비어 있는 영역(0,0,-1,-1)을 넘기면 블러 없이 알파 합성만 켜집니다. 영역은 호출 뒤 바로 지웁니다.
                IntPtr region = DesktopNative.CreateRectRgn(0, 0, -1, -1);
                DesktopNative.DWM_BLURBEHIND blur = new DesktopNative.DWM_BLURBEHIND
                {
                    dwFlags = DesktopNative.DWM_BB_ENABLE | DesktopNative.DWM_BB_BLURREGION,
                    fEnable = true,
                    hRgnBlur = region,
                    fTransitionOnMaximized = false,
                };

                DesktopNative.DwmEnableBlurBehindWindow(hwnd, ref blur);
                if (region != IntPtr.Zero)
                {
                    DesktopNative.DeleteObject(region);
                }
            }
            catch (Exception exception)
            {
                Log.Warning($"[DesktopWindow] DWM 투명 처리에 실패했습니다.\n{exception}");
            }
        }

        private static int GetDpi(IntPtr monitor)
        {
            try
            {
                if (DesktopNative.GetDpiForMonitor(monitor, DesktopNative.MDT_EFFECTIVE_DPI, out uint dpiX, out uint _) == 0 && dpiX > 0)
                {
                    return (int)dpiX;
                }
            }
            catch (Exception)
            {
                //== Shcore.dll 은 Windows 8.1 부터 있습니다. 없으면 기본값을 씁니다.
            }

            return DesktopMonitor.DefaultDpi;
        }

        private static RectInt ToRect(DesktopNative.RECT rect)
        {
            return new RectInt(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top);
        }

        [MonoPInvokeCallback(typeof(DesktopNative.MonitorEnumProc))]
        private static bool OnEnumMonitor(IntPtr hMonitor, IntPtr hdc, IntPtr lprcClip, IntPtr dwData)
        {
            try
            {
                EnumMonitorHandles.Add(hMonitor);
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
