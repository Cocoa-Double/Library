using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 트레이 클릭과 메뉴 상태 갱신을 매 프레임 메인 스레드에서 돌리는 내부 컴포넌트. DesktopTray 가 처음 필요할 때 숨은 오브젝트로 만들고 씬을 넘어 유지합니다.
    /// </summary>
    /// <remarks>DesktopWindow 의 Update 에서 돌리면 그 컴포넌트를 끈 동안 메뉴(종료 포함)가 먹히지 않아 따로 둡니다.</remarks>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-1100)]
    internal sealed class DesktopTrayPump : MonoBehaviour
    {
        private void Update()
        {
            DesktopTray.Tick(Time.unscaledTime);
        }

        private void OnDestroy()
        {
            DesktopTray.DetachPump(this);
        }
    }
}
