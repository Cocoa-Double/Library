namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 데스크톱 창을 어떻게 쓸지 정합니다.
    /// </summary>
    public enum DesktopWindowMode
    {
        /// <summary>
        /// 캐릭터 크기만 한 작은 창. 끌면 창 자체가 움직입니다.
        /// 그리는 영역이 작아 가볍고, 창 밖은 처음부터 운영체제가 처리하므로 클릭 통과 판정이 창 안에서만 일어납니다.
        /// </summary>
        CharacterWindow = 0,

        /// <summary>
        /// 모니터(또는 가상 데스크톱 전체)를 덮는 투명 창. 창은 고정이고, 끌면 대상 Transform 이 월드 공간에서 움직입니다.
        /// 캐릭터가 화면 끝까지 걸어 다니거나 여러 캐릭터를 띄울 때 씁니다. 화면 전체를 매 프레임 그리므로 CharacterWindow 보다 무겁습니다.
        /// </summary>
        Overlay = 1,
    }

    /// <summary>
    /// Overlay 모드에서 창이 덮을 영역.
    /// </summary>
    public enum DesktopOverlayArea
    {
        /// <summary>주 모니터 전체(작업 표시줄 포함).</summary>
        PrimaryMonitor = 0,

        /// <summary>DesktopWindowSettings.overlayMonitorIndex 번째 모니터. 없으면 주 모니터로 물러섭니다.</summary>
        MonitorByIndex = 1,

        /// <summary>모든 모니터를 감싸는 가상 데스크톱 사각형. 모니터 사이 빈 공간도 창에 포함됩니다.</summary>
        VirtualDesktop = 2,
    }

    /// <summary>
    /// 창 뒤를 비치게 하는 DWM 방식. 두 방식 모두 WS_EX_LAYERED 와 함께 씁니다.
    /// </summary>
    public enum DesktopTransparencyMethod
    {
        /// <summary>
        /// DwmEnableBlurBehindWindow 에 빈 영역을 넘깁니다(블러 없이 알파만 켜짐). 사내 프로젝트(wpc)에서 출시까지 검증한 조합이라 기본값입니다.
        /// </summary>
        BlurBehind = 0,

        /// <summary>
        /// DwmExtendFrameIntoClientArea 에 여백 -1 을 넘겨 클라이언트 전체를 "유리"로 만듭니다. 널리 알려진 방식이며 BlurBehind 가 맞지 않는 환경에서 시험해 보세요.
        /// </summary>
        ExtendFrame = 1,
    }
}
