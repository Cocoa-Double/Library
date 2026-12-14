#if COCOALIB_UGUI
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 이 UI(와 자식)는 알파와 상관없이 클릭을 받습니다. UiRaycastHitTester 가 봅니다.
    /// </summary>
    /// <remarks>
    /// 알파 0 인 Image 로 만든 넓은 클릭 영역, 페이드 중인 대화 상자처럼 "보이지 않아도 눌려야 하는" UI 에 붙이세요.
    /// 레이캐스트 대상(Raycast Target)이어야 판정에 잡힙니다.
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Desktop/Desktop Click Through Blocker")]
    [DisallowMultipleComponent]
    public sealed class DesktopClickThroughBlocker : MonoBehaviour
    {
    }
}
#endif
