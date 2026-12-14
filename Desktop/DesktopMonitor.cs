using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 모니터 하나의 정보. 좌표는 모두 데스크톱 픽셀(물리 픽셀)이며, 원점은 주 모니터 왼쪽 위이고 y 는 아래로 커집니다.
    /// </summary>
    /// <remarks>
    /// 유니티 화면 좌표(왼쪽 아래 원점, y 위로)와 방향이 반대입니다. 둘 사이 변환은 DesktopSpace 를 쓰세요.
    /// 주 모니터 왼쪽이나 위에 있는 모니터는 좌표가 음수입니다.
    /// </remarks>
    public readonly struct DesktopMonitor
    {
        /// <summary>Windows 기본 DPI. 배율 100% 에 해당합니다.</summary>
        public const int DefaultDpi = 96;

        /// <summary>"\\.\DISPLAY1" 같은 장치 이름. 에디터 모의 모니터는 "Editor" 입니다.</summary>
        public readonly string DeviceName;

        /// <summary>모니터 전체 사각형.</summary>
        public readonly RectInt Bounds;

        /// <summary>작업 표시줄과 도킹된 앱바를 뺀 작업 영역. 작업 표시줄이 아래에 있으면 yMax 가 작업 표시줄 위쪽 경계입니다.</summary>
        public readonly RectInt WorkArea;

        /// <summary>유효 DPI. 배율 150% 면 144 입니다.</summary>
        public readonly int Dpi;

        /// <summary>주 모니터인지.</summary>
        public readonly bool IsPrimary;

        public DesktopMonitor(string deviceName, RectInt bounds, RectInt workArea, int dpi, bool isPrimary)
        {
            DeviceName = deviceName ?? string.Empty;
            Bounds = bounds;
            WorkArea = workArea;
            Dpi = dpi > 0 ? dpi : DefaultDpi;
            IsPrimary = isPrimary;
        }

        /// <summary>배율. Dpi / 96 입니다.</summary>
        public float Scale
        {
            get { return Dpi / (float)DefaultDpi; }
        }

        public override string ToString()
        {
            return $"{DeviceName} {Bounds} work={WorkArea} dpi={Dpi}{(IsPrimary ? " primary" : string.Empty)}";
        }
    }
}
