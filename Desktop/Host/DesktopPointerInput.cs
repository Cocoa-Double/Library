using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 유니티 입력에서 마우스 위치와 주 버튼을 읽습니다. 에디터 모의와 Windows 가 아닌 플랫폼에서만 씁니다.
    /// </summary>
    /// <remarks>
    /// Input System 패키지가 있고 활성이면 그쪽을, 아니면 기존 Input Manager 를 씁니다. 둘 다 꺼져 있으면 입력이 없는 것으로 봅니다.
    /// Windows 플레이어는 창이 클릭 통과 중일 때 유니티가 마우스 입력을 받지 못하므로 이 클래스 대신 운영체제에서 직접 읽습니다.
    /// </remarks>
    internal static class DesktopPointerInput
    {
        public static bool TryGetPosition(out Vector2 position)
        {
#if COCOALIB_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse != null)
            {
                position = mouse.position.ReadValue();
                return true;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            position = Input.mousePosition;
            return true;
#else
            position = default;
            return false;
#endif
        }

        public static bool IsPrimaryButtonDown()
        {
#if COCOALIB_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse != null)
            {
                return mouse.leftButton.isPressed;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetMouseButton(0);
#else
            return false;
#endif
        }
    }
}
