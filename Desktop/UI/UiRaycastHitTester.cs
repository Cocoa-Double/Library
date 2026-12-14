#if COCOALIB_UGUI
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// uGUI 레이캐스트로 판정하는 히트 테스터. 커서 아래에 레이캐스트 대상 UI 가 있으면 Hit 입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 픽셀 테스터는 투명한 버튼(알파 0 인 Image 로 만든 클릭 영역)을 잡지 못합니다. 그런 UI 가 있으면 이 테스터를 함께 쓰세요.
    /// 반대로 거의 투명한 패널이 클릭을 다 막지 않도록, 그래픽 알파나 부모 CanvasGroup 알파가 Alpha Threshold 미만이면 건너뜁니다(wpc 와 같은 규칙).
    /// 단, 부모 중에 DesktopClickThroughBlocker 가 있으면 알파와 상관없이 Hit 입니다. 보이지 않는 클릭 영역은 이걸로 표시하세요.
    /// </para>
    /// <para>
    /// 씬에 EventSystem 이 있어야 합니다. 판정은 EventSystem.RaycastAll 을 쓰므로 Graphic Raycaster 와 Physics Raycaster 결과가 모두 들어옵니다.
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Desktop/UI Raycast Hit Tester")]
    [DisallowMultipleComponent]
    public sealed class UiRaycastHitTester : DesktopHitTesterBehaviour
    {
        [SerializeField]
        [Range(0f, 1f)]
        [Tooltip("이 알파 미만인 그래픽은 클릭을 막지 않습니다. DesktopClickThroughBlocker 가 붙은 UI 는 예외입니다.")]
        private float _alphaThreshold = 0.1f;

        private readonly List<RaycastResult> _results = new List<RaycastResult>();
        private readonly List<CanvasGroup> _canvasGroups = new List<CanvasGroup>();
        private PointerEventData _pointer;
        private EventSystem _pointerOwner;

        /// <summary>클릭을 막을 최소 알파.</summary>
        public float AlphaThreshold
        {
            get { return _alphaThreshold; }
            set { _alphaThreshold = Mathf.Clamp01(value); }
        }

        /// <summary>EventSystem 이 없으면 판정에 참여하지 않습니다. 참여한 채 늘 Miss 를 내면 다른 테스터가 없을 때 창이 영원히 클릭 통과가 됩니다.</summary>
        public override bool IsActive
        {
            get { return base.IsActive && EventSystem.current != null; }
        }

        public override DesktopHitResult HitTest(Vector2 screenPoint)
        {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null)
            {
                return DesktopHitResult.Miss;
            }

            if (_pointer == null || _pointerOwner != eventSystem)
            {
                _pointer = new PointerEventData(eventSystem);
                _pointerOwner = eventSystem;
            }

            _pointer.Reset();
            _pointer.position = screenPoint;
            _results.Clear();
            eventSystem.RaycastAll(_pointer, _results);

            try
            {
                for (int i = 0; i < _results.Count; i++)
                {
                    GameObject hit = _results[i].gameObject;
                    if (hit == null)
                    {
                        continue;
                    }

                    if (hit.GetComponentInParent<DesktopClickThroughBlocker>() != null)
                    {
                        return DesktopHitResult.Hit;
                    }

                    if (IsVisibleEnough(hit))
                    {
                        return DesktopHitResult.Hit;
                    }
                }

                return DesktopHitResult.Miss;
            }
            finally
            {
                _results.Clear();
            }
        }

        private bool IsVisibleEnough(GameObject target)
        {
            Graphic graphic = target.GetComponent<Graphic>();
            if (graphic != null && graphic.color.a < _alphaThreshold)
            {
                return false;
            }

            //== 부모 CanvasGroup 알파는 곱해지므로 모두 곱한 값으로 봅니다. ignoreParentGroups 를 만나면 거기서 멈춥니다.
            float alpha = 1f;
            _canvasGroups.Clear();
            target.GetComponentsInParent(false, _canvasGroups);
            for (int i = 0; i < _canvasGroups.Count; i++)
            {
                CanvasGroup group = _canvasGroups[i];
                alpha *= group.alpha;
                if (group.ignoreParentGroups)
                {
                    break;
                }
            }

            _canvasGroups.Clear();
            return alpha >= _alphaThreshold;
        }
    }
}
#endif
