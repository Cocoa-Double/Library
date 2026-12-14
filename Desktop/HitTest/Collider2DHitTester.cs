#if COCOALIB_PHYSICS2D
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 커서 아래에 Collider2D 가 있는지로 판정하는 히트 테스터.
    /// </summary>
    /// <remarks>
    /// GPU 를 기다리지 않아 즉시 답하고, 보이는 모양과 상관없이 클릭 영역을 직접 정할 수 있습니다(예: 작은 캐릭터를 넉넉하게 잡기).
    /// 픽셀 테스터와 함께 쓰면 둘 중 하나라도 Hit 이면 클릭을 받습니다. 판정만 하려면 콜라이더를 트리거로 두세요.
    /// 원근 카메라도 되도록 카메라에서 쏜 광선과 2D 콜라이더의 교차로 찾습니다.
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Desktop/Collider2D Hit Tester")]
    [DisallowMultipleComponent]
    public sealed class Collider2DHitTester : DesktopHitTesterBehaviour
    {
        [SerializeField]
        [Tooltip("비우면 Camera.main 을 씁니다.")]
        private Camera _camera;

        [SerializeField]
        [Tooltip("판정할 레이어.")]
        private LayerMask _layerMask = ~0;

        /// <summary>판정에 쓰는 카메라.</summary>
        public Camera Camera
        {
            get { return _camera != null ? _camera : Camera.main; }
            set { _camera = value; }
        }

        /// <summary>판정할 레이어.</summary>
        public LayerMask LayerMask
        {
            get { return _layerMask; }
            set { _layerMask = value; }
        }

        public override DesktopHitResult HitTest(Vector2 screenPoint)
        {
            Camera camera = Camera;
            if (camera == null)
            {
                return DesktopHitResult.Miss;
            }

            Ray ray = camera.ScreenPointToRay(new Vector3(screenPoint.x, screenPoint.y, 0f));
            RaycastHit2D hit = Physics2D.GetRayIntersection(ray, Mathf.Infinity, _layerMask);
            return hit.collider != null ? DesktopHitResult.Hit : DesktopHitResult.Miss;
        }
    }
}
#endif
