using System;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 캐릭터를 눌러 끌 수 있게 합니다. 캐릭터(또는 그 부모)에 붙입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 주 버튼이 눌린 순간 창이 클릭을 받는 상태(히트 테스트가 Hit)이고, 커서 바로 아래 창이 이 창이며, 커서가 이 오브젝트의 렌더러 경계 안이면 "눌림" 으로 봅니다.
    /// 눌린 채 Drag Threshold 이상 움직이면 DesktopWindow.BeginDrag 를 부릅니다. 그보다 적게 움직이고 놓으면 Clicked 가 발생합니다.
    /// </para>
    /// <para>
    /// 버튼 상태와 커서는 DesktopWindow 호스트를 통해 운영체제에서 직접 읽습니다. 그래서 유니티 입력 설정(Input Manager / Input System)과 상관없이 동작하고,
    /// 창이 막 클릭 통과에서 돌아온 프레임에도 누름을 놓치지 않습니다. 에디터에서는 게임 뷰 마우스를 씁니다.
    /// </para>
    /// <para>
    /// 캐릭터 창 모드에서는 창이 움직이고, Overlay 모드에서는 Target(비우면 이 Transform)이 움직입니다.
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Desktop/Desktop Drag Handle")]
    [DisallowMultipleComponent]
    public sealed class DesktopDragHandle : MonoBehaviour
    {
        #region Serialized Fields

        [SerializeField]
        [Tooltip("Overlay 모드에서 움직일 대상. 비우면 이 Transform.")]
        private Transform _target;

        [SerializeField]
        [Tooltip("커서가 이 오브젝트(자식 포함)의 렌더러 경계 안일 때만 끕니다. 여러 캐릭터를 띄우는 Overlay 에서 어느 캐릭터를 눌렀는지 가립니다.")]
        private bool _requireBoundsHit = true;

        [SerializeField]
        [Min(0)]
        [Tooltip("배율 100% 기준 이만큼(픽셀) 움직여야 끌기로 봅니다. 그 전에 놓으면 클릭입니다.")]
        private int _dragThreshold = 4;

        #endregion

        #region Fields

        private bool _wasDown;
        private bool _isPressed;
        private Vector2Int _pressCursor;

        #endregion

        #region Events

        /// <summary>끌지 않고 눌렀다 놓았을 때.</summary>
        public event Action Clicked;

        #endregion

        #region Properties

        /// <summary>Overlay 모드에서 움직일 대상.</summary>
        public Transform Target
        {
            get { return _target != null ? _target : transform; }
            set { _target = value; }
        }

        /// <summary>눌려서 끌기 문턱을 기다리는 중인지.</summary>
        public bool IsPressed
        {
            get { return _isPressed; }
        }

        #endregion

        #region Unity Messages

        private void OnDisable()
        {
            _isPressed = false;
            _wasDown = false;
        }

        private void Update()
        {
            DesktopWindow window = DesktopWindow.Current;
            if (window == null || window.Host == null)
            {
                return;
            }

            IDesktopWindowHost host = window.Host;
            bool down = host.IsPrimaryButtonDown;
            bool hasCursor = host.TryGetCursor(out Vector2Int cursor);

            if (down && !_wasDown)
            {
                _isPressed = hasCursor && !window.IsDragging && window.IsSolid && host.IsWindowUnderCursor(cursor) && (!_requireBoundsHit || ContainsCursor(window, cursor));
                _pressCursor = cursor;
            }
            else if (down && _isPressed && hasCursor)
            {
                int threshold = Mathf.RoundToInt(_dragThreshold * GetScale(cursor));
                Vector2Int delta = cursor - _pressCursor;
                if (Mathf.Abs(delta.x) > threshold || Mathf.Abs(delta.y) > threshold)
                {
                    _isPressed = false;
                    window.BeginDragAt(Target, _pressCursor);
                }
            }
            else if (!down && _wasDown)
            {
                if (_isPressed)
                {
                    _isPressed = false;
                    Clicked?.Invoke();
                }
            }

            _wasDown = down;
        }

        #endregion

        #region Private Methods

        private bool ContainsCursor(DesktopWindow window, Vector2Int cursor)
        {
            //== 렌더러가 없으면 경계 검사 없이 허용합니다(TryGetDesktopRect 가 1 픽셀 사각형을 주므로 따로 확인).
            if (GetComponentInChildren<Renderer>() == null)
            {
                return true;
            }

            return window.TryGetDesktopRect(transform, out RectInt rect) && rect.Contains(cursor);
        }

        private static float GetScale(Vector2Int cursor)
        {
            return DesktopSpace.TryGetMonitorAt(cursor, out DesktopMonitor monitor) ? monitor.Scale : 1f;
        }

        #endregion
    }
}
