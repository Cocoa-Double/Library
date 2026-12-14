using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 운영체제 창을 건드리지 않는 호스트. 에디터와 Windows 가 아닌 플랫폼에서 씁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 에디터 창을 투명하게 하거나 옮기면 에디터 자체가 망가지므로 실제 창은 절대 다루지 않습니다.
    /// 대신 게임 뷰를 "창" 으로 보고, 현재 해상도 크기의 가짜 모니터 하나(아래 48 픽셀은 작업 표시줄로 침)를 둡니다.
    /// 그래서 클릭 통과 판정, 끌기, 가장자리 붙이기, 위치 기억을 에디터에서 그대로 시험할 수 있습니다.
    /// </para>
    /// <para>
    /// 커서는 게임 뷰 안의 마우스 위치입니다. 실제 창은 움직이지 않으므로, 캐릭터 창 모드에서 끈 결과는 가상의 창 사각형에만 반영되고 게임 뷰 오버레이에 표시됩니다.
    /// 이때 커서 좌표에 가상의 창 위치를 더하지 않습니다. 더하면 창이 움직일 때 커서도 같이 움직인 것처럼 보여 끌기가 폭주합니다.
    /// </para>
    /// </remarks>
    internal sealed class NullDesktopWindowHost : IDesktopWindowHost
    {
        //== 에디터 모의 작업 표시줄 높이.
        private const int SimulatedTaskbarHeight = 48;

        private RectInt _virtualRect;
        private bool _hasVirtualRect;

        public bool IsNative
        {
            get { return false; }
        }

        public bool IsValid
        {
            get { return true; }
        }

        public bool IsMinimized
        {
            get { return false; }
        }

        public int DisplayChangeCount
        {
            get { return 0; }
        }

        public bool IsPrimaryButtonDown
        {
            get { return DesktopPointerInput.IsPrimaryButtonDown(); }
        }

        public bool Poll(float now)
        {
            return false;
        }

        public bool TryGetWindowRect(out RectInt rect)
        {
            if (!_hasVirtualRect || _virtualRect.width != Screen.width || _virtualRect.height != Screen.height)
            {
                _virtualRect = new RectInt(_hasVirtualRect ? _virtualRect.position : Vector2Int.zero, new Vector2Int(Screen.width, Screen.height));
                _hasVirtualRect = true;
            }

            rect = _virtualRect;
            return true;
        }

        public bool TryGetClientOrigin(out Vector2Int origin)
        {
            //== 커서 좌표와 같은 기준(게임 뷰 왼쪽 위 = 0,0)을 씁니다. 클래스 설명 참고.
            origin = Vector2Int.zero;
            return true;
        }

        public void SetWindowRect(RectInt rect, bool resize)
        {
            _virtualRect = new RectInt(rect.position, resize ? rect.size : new Vector2Int(Screen.width, Screen.height));
            _hasVirtualRect = true;
        }

        public bool TryGetCursor(out Vector2Int position)
        {
            if (!DesktopPointerInput.TryGetPosition(out Vector2 screen))
            {
                position = default;
                return false;
            }

            //== 유니티 화면 좌표(아래가 0)를 데스크톱 방향(위가 0)으로 뒤집습니다.
            position = new Vector2Int(Mathf.FloorToInt(screen.x), Screen.height - 1 - Mathf.FloorToInt(screen.y));
            return true;
        }

        public bool IsWindowUnderCursor(Vector2Int cursor)
        {
            return cursor.x >= 0 && cursor.y >= 0 && cursor.x < Screen.width && cursor.y < Screen.height;
        }

        public void GetMonitors(List<DesktopMonitor> result)
        {
            result.Clear();
            Resolution resolution = Screen.currentResolution;
            int width = Mathf.Max(resolution.width, Screen.width);
            int height = Mathf.Max(resolution.height, Screen.height);
            RectInt bounds = new RectInt(0, 0, width, height);
            RectInt work = new RectInt(0, 0, width, Mathf.Max(1, height - SimulatedTaskbarHeight));
            int dpi = Screen.dpi > 0f ? Mathf.RoundToInt(Screen.dpi) : DesktopMonitor.DefaultDpi;
            result.Add(new DesktopMonitor("Editor", bounds, work, dpi, true));
        }

        public void ApplyStyle(DesktopWindowStyle style, bool force)
        {
        }

        public void SetClickThrough(bool clickThrough)
        {
        }

        public void Focus()
        {
        }

        public void Dispose()
        {
        }
    }
}
