using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 창에 적용할 모양. DesktopWindow 가 설정에서 만들어 호스트에 넘깁니다.
    /// </summary>
    internal struct DesktopWindowStyle
    {
        public bool AlwaysOnTop;
        public bool HideFromTaskbar;
        public float Opacity;
        public DesktopTransparencyMethod TransparencyMethod;
    }

    /// <summary>
    /// 운영체제 창을 다루는 부분을 감싼 계약. Windows 플레이어는 Win32DesktopWindowHost, 그 밖(에디터 포함)은 NullDesktopWindowHost 를 씁니다.
    /// </summary>
    /// <remarks>
    /// DesktopWindow 와 그 도우미들은 이 계약만 보고 동작하므로 끌기, 클릭 통과, 배치 계산 코드가 플랫폼마다 갈라지지 않습니다.
    /// 모든 메서드는 메인 스레드에서만 부릅니다. 좌표는 데스크톱 픽셀(왼쪽 위 원점, y 아래로)입니다.
    /// </remarks>
    internal interface IDesktopWindowHost : IDisposable
    {
        /// <summary>실제 운영체제 창을 다루는지. false 면 에디터 모의 또는 지원하지 않는 플랫폼입니다.</summary>
        bool IsNative { get; }

        /// <summary>창 핸들을 갖고 있는지.</summary>
        bool IsValid { get; }

        /// <summary>창이 최소화되어 있는지.</summary>
        bool IsMinimized { get; }

        /// <summary>모니터 구성이 바뀌었을 수 있을 때마다 늘어나는 값.</summary>
        int DisplayChangeCount { get; }

        /// <summary>
        /// 매 프레임 부릅니다. 핸들을 잃었으면 다시 찾고, 최소화 복귀나 DWM 합성 재개처럼 투명 처리가 풀렸을 수 있는 일이 있었으면 true 를 돌려줍니다.
        /// </summary>
        bool Poll(float now);

        /// <summary>창 사각형.</summary>
        bool TryGetWindowRect(out RectInt rect);

        /// <summary>클라이언트 영역 왼쪽 위의 데스크톱 좌표. 유니티 화면 좌표와 데스크톱 좌표를 오가는 기준점입니다.</summary>
        bool TryGetClientOrigin(out Vector2Int origin);

        /// <summary>창을 옮깁니다. resize 가 false 면 크기는 그대로 둡니다.</summary>
        void SetWindowRect(RectInt rect, bool resize);

        /// <summary>커서의 데스크톱 좌표.</summary>
        bool TryGetCursor(out Vector2Int position);

        /// <summary>커서 바로 아래 최상위 창이 이 창인지. 다른 창이 위를 덮고 있으면 false 입니다. 클릭 통과 중에도 정확해야 합니다.</summary>
        bool IsWindowUnderCursor(Vector2Int cursor);

        /// <summary>주 마우스 버튼(왼손잡이 설정이면 오른쪽)이 눌려 있는지. 창이 입력을 받지 않는 동안에도 정확해야 합니다.</summary>
        bool IsPrimaryButtonDown { get; }

        /// <summary>모니터 목록을 채웁니다. 주 모니터가 맨 앞입니다.</summary>
        void GetMonitors(List<DesktopMonitor> result);

        /// <summary>테두리 제거, 투명, 레이어드, 맨 위, 작업 표시줄 숨김, 불투명도를 적용합니다. force 면 바뀐 것이 없어도 다시 씁니다.</summary>
        void ApplyStyle(DesktopWindowStyle style, bool force);

        /// <summary>클릭 통과를 켜거나 끕니다. 마지막으로 쓴 값과 같으면 아무 것도 하지 않습니다.</summary>
        void SetClickThrough(bool clickThrough);

        /// <summary>창을 앞으로 가져옵니다. 최소화되어 있으면 복원합니다.</summary>
        void Focus();
    }

    /// <summary>
    /// 플랫폼에 맞는 호스트를 만듭니다.
    /// </summary>
    internal static class DesktopWindowHost
    {
        public static IDesktopWindowHost Create()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return new Win32DesktopWindowHost();
#else
            return new NullDesktopWindowHost();
#endif
        }
    }
}
