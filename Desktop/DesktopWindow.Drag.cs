using System;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    public sealed partial class DesktopWindow
    {
        #region Fields - Drag

        private bool _isDragging;
        private Transform _dragTarget;
        private Vector2Int _dragStartCursor;
        private RectInt _dragStartRect;
        private Vector2 _dragPivotOffset;
        private float _dragTargetZ;

        //== CharacterWindow: 붙이기 기준 사각형(내용 경계) 왼쪽 위가 창 왼쪽 위에서 떨어진 거리.
        private Vector2Int _dragContentOffset;
        private Vector2Int _dragWindowSize;

        #endregion

        #region Events - Drag

        /// <summary>끌기가 시작됐을 때. 인자는 Overlay 모드의 대상(캐릭터 창 모드는 BeginDrag 에 넘긴 값, 없으면 null)입니다.</summary>
        public event Action<Transform> DragStarted;

        /// <summary>끌기가 끝났을 때.</summary>
        public event Action<Transform> DragEnded;

        #endregion

        #region Properties - Drag

        /// <summary>끄는 중인지.</summary>
        public bool IsDragging
        {
            get { return _isDragging; }
        }

        /// <summary>끄는 대상. 캐릭터 창 모드에서는 BeginDrag 에 넘긴 값입니다.</summary>
        public Transform DragTarget
        {
            get { return _dragTarget; }
        }

        #endregion

        #region Public Methods - Drag

        /// <summary>
        /// 지금 커서 위치에서 끌기를 시작합니다. 주 버튼을 놓으면 끝납니다.
        /// 캐릭터 창 모드는 창이, Overlay 모드는 target(비우면 Overlay Drag Target)이 움직입니다.
        /// </summary>
        /// <returns>시작했으면 true. 이미 끄는 중이거나 창이 준비되지 않았거나 Overlay 대상이 없으면 false.</returns>
        /// <remarks>주 버튼이 눌린 상태에서 불러야 합니다. 보통은 DesktopDragHandle 이 대신 부릅니다.</remarks>
        public bool BeginDrag(Transform target = null)
        {
            return BeginDragAt(target, null);
        }

        /// <summary>끌기를 끝냅니다. 위치를 기억하고, 화면 밖으로 나갔으면 가장 가까운 모니터 작업 영역 안으로 되돌립니다.</summary>
        public void EndDrag()
        {
            if (!_isDragging)
            {
                return;
            }

            _isDragging = false;
            Transform target = _dragTarget;
            _dragTarget = null;

            if (Settings.mode == DesktopWindowMode.CharacterWindow && _host != null && _host.TryGetWindowRect(out RectInt rect))
            {
                //== 모니터 사이 빈 곳이나 화면 밖에 놓였으면 주 모니터 기본 자리로 날리지 않고, 가장 많이 겹치거나 가장 가까운 모니터 작업 영역 안으로 밀어 넣습니다.
                RectInt content = GetCharacterContentRect(rect, out Vector2Int offset);
                RectInt visible = DesktopPlacement.ResolveVisible(_monitors, content);
                if (visible.position != content.position)
                {
                    _host.SetWindowRect(new RectInt(visible.position - offset, rect.size), false);
                }
            }

            RecordPlacement();

            //== 끌기 동안 SetWindowPos 를 반복하면 일부 환경에서 투명이 풀려 wpc 처럼 끝날 때 다시 적용합니다.
            ForceReapply();

            try
            {
                DragEnded?.Invoke(target);
            }
            catch (Exception exception)
            {
                Log.Error($"[DesktopWindow] DragEnded 처리 중 예외.\n{exception}");
            }
        }

        #endregion

        #region Internal Methods - Drag

        //== startCursor 를 주면 그 지점에서 누른 것으로 계산합니다. 끌기 문턱을 넘은 뒤 시작해도 대상이 커서에서 밀리지 않게 하려는 것입니다.
        internal bool BeginDragAt(Transform target, Vector2Int? startCursor)
        {
            if (!_isApplied || _isDragging || _host == null || !_host.TryGetCursor(out Vector2Int cursor))
            {
                return false;
            }

            if (Settings.mode == DesktopWindowMode.CharacterWindow)
            {
                if (!_host.TryGetWindowRect(out RectInt rect))
                {
                    return false;
                }

                //== 붙이기와 제한은 내용 경계(지정했을 때) 기준으로 계산하고, 창은 그만큼 떨어진 자리에 둡니다.
                _dragStartRect = GetCharacterContentRect(rect, out _dragContentOffset);
                _dragWindowSize = rect.size;
                _dragPivotOffset = Vector2.zero;
            }
            else
            {
                target = target != null ? target : _overlayDragTarget;
                if (target == null || !TryGetDesktopRect(target, out RectInt rect))
                {
                    Log.Warning("[DesktopWindow] Overlay 모드에서 끌 대상이 없습니다. BeginDrag 에 Transform 을 넘기거나 Overlay Drag Target 을 지정하세요.", LogColor.Yellow);
                    return false;
                }

                _dragStartRect = rect;
                _dragPivotOffset = DesktopSpace.WorldToDesktop(target.position, TargetCamera) - rect.position;
                _dragTargetZ = target.position.z;

                //== 실제로 끈 대상을 기억해, Overlay Drag Target 이 없을 때 위치 기록 대상으로 씁니다.
                _lastDraggedOverlayTarget = target;
            }

            _dragTarget = target;
            _dragStartCursor = startCursor ?? cursor;
            _isDragging = true;

            try
            {
                DragStarted?.Invoke(target);
            }
            catch (Exception exception)
            {
                Log.Error($"[DesktopWindow] DragStarted 처리 중 예외.\n{exception}");
            }

            return true;
        }

        #endregion

        #region Private Methods - Drag

        //== CharacterWindow 에서 붙이기·제한 기준 사각형. Content Bounds 를 지정했으면 그 렌더러 경계(창 안으로 자름), 아니면 창 사각형입니다.
        //== offset 은 창 왼쪽 위에서 그 사각형 왼쪽 위까지의 거리입니다. 클라이언트 원점 기준으로 재므로 에디터 모의(창 위치가 가상)에서도 맞습니다.
        private RectInt GetCharacterContentRect(RectInt windowRect, out Vector2Int offset)
        {
            offset = Vector2Int.zero;
            if (_contentBounds == null || _host == null || !_host.TryGetClientOrigin(out Vector2Int origin) || !TryGetDesktopRect(_contentBounds, out RectInt content))
            {
                return windowRect;
            }

            //== 창(클라이언트) 밖으로 나간 부분은 보이지 않으므로 잘라 냅니다.
            Vector2Int local = content.position - origin;
            int xMin = Mathf.Max(0, local.x);
            int yMin = Mathf.Max(0, local.y);
            int xMax = Mathf.Min(windowRect.width, local.x + content.width);
            int yMax = Mathf.Min(windowRect.height, local.y + content.height);
            if (xMax <= xMin || yMax <= yMin)
            {
                return windowRect;
            }

            offset = new Vector2Int(xMin, yMin);
            return new RectInt(windowRect.position + offset, new Vector2Int(xMax - xMin, yMax - yMin));
        }

        private void TickDrag()
        {
            if (!_isDragging)
            {
                return;
            }

            //== 버튼 상태는 운영체제에서 직접 읽습니다. 창이 커서를 놓쳐도(빠르게 끌기) 놓은 순간을 알 수 있습니다.
            bool overlay = Settings.mode == DesktopWindowMode.Overlay;
            if (!_host.IsPrimaryButtonDown || (overlay && _dragTarget == null))
            {
                EndDrag();
                return;
            }

            if (!_host.TryGetCursor(out Vector2Int cursor))
            {
                return;
            }

            //== 두 모드 공통: 시작 사각형을 커서 이동만큼 옮기고, 가장자리에 붙이고, 영역 안으로 밀어 넣습니다. 다른 것은 결과를 어디에 쓰느냐뿐입니다.
            RectInt rect = new RectInt(_dragStartRect.position + (cursor - _dragStartCursor), _dragStartRect.size);
            if (Settings.snapToEdges)
            {
                rect = DesktopPlacement.SnapToEdges(_monitors, rect, _snapDistance);
            }

            if (!overlay)
            {
                //== 가상 데스크톱 사각형 안으로만 제한합니다. 모니터 하나로 제한하면 모니터 사이를 넘어갈 수 없습니다. 모니터 사이 빈 곳에 놓이면 EndDrag 가 되돌립니다.
                rect = DesktopPlacement.ClampInside(rect, DesktopPlacement.GetVirtualBounds(_monitors));
                _host.SetWindowRect(new RectInt(rect.position - _dragContentOffset, _dragWindowSize), false);
                return;
            }

            rect = DesktopPlacement.ClampInside(rect, DesktopSpace.ClientRect);
            Vector2 pivot = rect.position + _dragPivotOffset;
            _dragTarget.position = DesktopSpace.DesktopToWorld(pivot, _dragTargetZ, TargetCamera);
        }

        #endregion
    }
}
