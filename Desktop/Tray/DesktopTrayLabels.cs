using System;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 트레이 내장 항목의 표시 문구. 비워 두면 그 항목을 메뉴에서 뺍니다.
    /// </summary>
    /// <remarks>현지화하려면 실행 중 DesktopWindow.SetTrayLabels 로 바꾼 값을 넘기세요.</remarks>
    [Serializable]
    public sealed class DesktopTrayLabels
    {
        [Tooltip("항상 위 토글.")]
        public string alwaysOnTop = "항상 위";

        [Tooltip("작업 표시줄 표시 토글. 체크되어 있으면 작업 표시줄에 보입니다.")]
        public string showInTaskbar = "작업 표시줄에 표시";

        [Tooltip("클릭 통과 토글. 끄면 창 전체가 클릭을 받습니다(투명한 곳 포함).")]
        public string clickThrough = "클릭 통과";

        [Tooltip("위치 초기화. 창(또는 Overlay 대상)을 주 모니터 기본 자리(작업 영역 아래 가운데)로 되돌립니다. 화면 밖으로 사라진 펫을 찾을 때 씁니다.")]
        public string resetPosition = "위치 초기화";

        [Tooltip("불투명도 하위 메뉴.")]
        public string opacity = "불투명도";

        [Tooltip("불투명도 단계 문구. {0} 에 백분율이 들어갑니다.")]
        public string opacityStepFormat = "{0}%";

        [Tooltip("불투명도 단계(백분율). 10~100 사이 값만 씁니다.")]
        public int[] opacitySteps = { 100, 90, 80, 70, 60, 50, 40 };

        [Tooltip("Windows 시작 시 자동 실행 토글. 자동 실행을 지원하지 않는 환경에서는 회색으로 보입니다.")]
        public string launchOnStartup = "Windows 시작 시 실행";

        [Tooltip("종료.")]
        public string quit = "종료";

        /// <summary>깊은 복사본.</summary>
        public DesktopTrayLabels Clone()
        {
            DesktopTrayLabels clone = (DesktopTrayLabels)MemberwiseClone();
            clone.opacitySteps = opacitySteps != null ? (int[])opacitySteps.Clone() : null;
            return clone;
        }
    }
}
