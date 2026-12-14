using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    public sealed partial class DesktopWindow
    {
        #region Static Fields

        private static readonly List<Renderer> RendererBuffer = new List<Renderer>();

        #endregion

        #region Fields

        private bool _hasLaidOut;

        #endregion

        #region Public Methods - Layout

        /// <summary>
        /// 대상의 렌더러 경계를 데스크톱 사각형으로 구합니다. 렌더러가 없으면 피벗 위치의 1 픽셀 사각형입니다.
        /// </summary>
        public bool TryGetDesktopRect(Transform target, out RectInt rect)
        {
            rect = default;
            if (target == null)
            {
                return false;
            }

            Camera camera = TargetCamera;
            RendererBuffer.Clear();
            target.GetComponentsInChildren(false, RendererBuffer);

            bool hasBounds = false;
            Bounds bounds = default;
            for (int i = 0; i < RendererBuffer.Count; i++)
            {
                Renderer renderer = RendererBuffer[i];
                if (!renderer.enabled)
                {
                    continue;
                }

                if (hasBounds)
                {
                    bounds.Encapsulate(renderer.bounds);
                }
                else
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
            }

            RendererBuffer.Clear();

            if (!hasBounds)
            {
                Vector2 pivot = DesktopSpace.WorldToDesktop(target.position, camera);
                rect = new RectInt(Mathf.RoundToInt(pivot.x), Mathf.RoundToInt(pivot.y), 1, 1);
                return true;
            }

            Vector2 a = DesktopSpace.WorldToDesktop(new Vector3(bounds.min.x, bounds.min.y, bounds.center.z), camera);
            Vector2 b = DesktopSpace.WorldToDesktop(new Vector3(bounds.max.x, bounds.max.y, bounds.center.z), camera);
            int xMin = Mathf.FloorToInt(Mathf.Min(a.x, b.x));
            int yMin = Mathf.FloorToInt(Mathf.Min(a.y, b.y));
            int xMax = Mathf.CeilToInt(Mathf.Max(a.x, b.x));
            int yMax = Mathf.CeilToInt(Mathf.Max(a.y, b.y));
            rect = new RectInt(xMin, yMin, Mathf.Max(1, xMax - xMin), Mathf.Max(1, yMax - yMin));
            return true;
        }

        /// <summary>
        /// 위치 초기화. CharacterWindow 는 창(내용 경계 기준)을, Overlay 는 기억 대상(RememberedOverlayTarget)을 주 모니터 작업 영역 아래 가운데로 옮기고 그 위치를 기억합니다.
        /// 화면 밖으로 사라진 펫을 찾을 때 씁니다. 트레이 내장 항목 "위치 초기화" 가 부릅니다.
        /// </summary>
        public void ResetPosition()
        {
            if (!_isApplied || _host == null)
            {
                return;
            }

            EndDrag();
            if (Settings.mode == DesktopWindowMode.CharacterWindow)
            {
                if (!_host.TryGetWindowRect(out RectInt window))
                {
                    return;
                }

                RectInt content = GetCharacterContentRect(window, out Vector2Int offset);
                RectInt target = DesktopPlacement.GetDefaultRect(_monitors, content.size);
                _host.SetWindowRect(new RectInt(target.position - offset, window.size), false);
            }
            else
            {
                Transform target = RememberedOverlayTarget;
                if (target == null || !TryGetDesktopRect(target, out RectInt rect))
                {
                    return;
                }

                RectInt destination = DesktopPlacement.ClampInside(DesktopPlacement.GetDefaultRect(_monitors, rect.size), DesktopSpace.ClientRect);
                Vector2 pivot = DesktopSpace.WorldToDesktop(target.position, TargetCamera) + (Vector2)(destination.position - rect.position);
                target.position = DesktopSpace.DesktopToWorld(pivot, target.position.z, TargetCamera);
            }

            RecordPlacement();
            ForceReapply();
        }

        #endregion

        #region Private Methods - Layout

        //== 모드에 맞게 창 사각형을 정해 적용합니다. restore 면 이 모니터 배치에서 기억한 위치를 씁니다.
        private void ApplyLayout(bool restore)
        {
            if (!_isApplied || _host == null)
            {
                return;
            }

            if (_layoutRoutine != null)
            {
                StopCoroutine(_layoutRoutine);
                _layoutRoutine = null;
            }

            bool overlay = Settings.mode == DesktopWindowMode.Overlay;
            RectInt rect = overlay ? ComputeOverlayRect() : ComputeCharacterRect(restore);
            _hasLaidOut = true;
            _layoutRoutine = StartCoroutine(LayoutRoutine(rect, overlay));
        }

        private IEnumerator LayoutRoutine(RectInt rect, bool overlay)
        {
            _host.SetWindowRect(rect, true);

            if (_host.IsNative)
            {
                //== 유니티는 WM_SIZE 를 받아 스왑체인 크기를 바꿉니다. 두 프레임 뒤에도 화면 크기가 다르면(Resizable Window 꺼짐 등) 해상도 API 로 맞추고 위치를 다시 잡습니다.
                yield return null;
                yield return null;

                if (Screen.width != rect.width || Screen.height != rect.height)
                {
                    Screen.SetResolution(rect.width, rect.height, FullScreenMode.Windowed);
                    yield return null;
                    yield return null;
                    _host.SetWindowRect(rect, true);
                }
            }

            //== 크기 변경과 해상도 API 는 창 스타일을 되돌리기도 해 마지막에 강제로 다시 적용합니다.
            ApplyStyle(true);
            if (overlay)
            {
                RestoreOverlayTarget();
            }

            _clickThrough.Invalidate();
            _layoutRoutine = null;
        }

        private RectInt ComputeCharacterRect(bool restore)
        {
            Vector2Int size = _characterWindowSize;
            DesktopWindowSettings settings = Settings;

            if (restore && settings.rememberPosition)
            {
                DesktopPlacementRecord record = settings.FindPlacement(_layoutKey, DesktopWindowMode.CharacterWindow);
                if (record != null)
                {
                    return DesktopPlacement.ResolveRestore(_monitors, new RectInt(record.x, record.y, size.x, size.y));
                }
            }

            //== 처음이면 주 모니터 아래 가운데, 이미 자리를 잡은 뒤면(크기만 바뀐 경우 등) 지금 자리를 보이는 곳으로만 밀어 넣습니다.
            if (_hasLaidOut && settings.mode == DesktopWindowMode.CharacterWindow && _host.TryGetWindowRect(out RectInt current) && current.width == size.x && current.height == size.y)
            {
                return DesktopPlacement.ResolveRestore(_monitors, current);
            }

            return DesktopPlacement.GetDefaultRect(_monitors, size);
        }

        private RectInt ComputeOverlayRect()
        {
            DesktopWindowSettings settings = Settings;
            RectInt rect;
            if (settings.overlayArea == DesktopOverlayArea.VirtualDesktop)
            {
                rect = DesktopPlacement.GetVirtualBounds(_monitors);
            }
            else
            {
                int index = settings.overlayArea == DesktopOverlayArea.MonitorByIndex && settings.overlayMonitorIndex < _monitors.Count ? settings.overlayMonitorIndex : DesktopPlacement.FindPrimaryMonitor(_monitors);
                rect = index >= 0 ? _monitors[index].Bounds : new RectInt(0, 0, Screen.width, Screen.height);
            }

            //== 셸의 전체 화면 감지를 피하려고 아래 1 픽셀을 비웁니다. 작업 표시줄 위에 서는 캐릭터에는 영향이 없습니다.
            if (_overlayAvoidFullscreenDetection && rect.height > 1)
            {
                rect.height -= 1;
            }

            return rect;
        }

        //== Overlay 로 들어왔거나 영역이 바뀌었을 때 기억 대상(RememberedOverlayTarget)을 기억한 위치로 옮기거나, 영역 밖이면 안으로 밀어 넣습니다.
        private void RestoreOverlayTarget()
        {
            Transform target = RememberedOverlayTarget;
            if (target == null)
            {
                return;
            }

            RectInt area = DesktopSpace.ClientRect;
            DesktopWindowSettings settings = Settings;
            if (settings.rememberPosition)
            {
                DesktopPlacementRecord record = settings.FindPlacement(_layoutKey, DesktopWindowMode.Overlay);
                if (record != null && area.Contains(new Vector2Int(record.x, record.y)))
                {
                    target.position = DesktopSpace.DesktopToWorld(new Vector2(record.x, record.y), target.position.z, TargetCamera);
                }
            }

            KeepInside(target, area);
        }

        private void KeepInside(Transform target, RectInt area)
        {
            if (!TryGetDesktopRect(target, out RectInt rect))
            {
                return;
            }

            RectInt clamped = DesktopPlacement.ClampInside(rect, area);
            if (clamped.position == rect.position)
            {
                return;
            }

            Vector2 pivot = DesktopSpace.WorldToDesktop(target.position, TargetCamera) + (Vector2)(clamped.position - rect.position);
            target.position = DesktopSpace.DesktopToWorld(pivot, target.position.z, TargetCamera);
        }

        //== 지금 위치를 이 모니터 배치에 기록하고 저장을 예약합니다. 캐릭터 창은 창 왼쪽 위, Overlay 는 끌기 대상 피벗의 데스크톱 좌표입니다.
        private void RecordPlacement()
        {
            if (!_isApplied || _host == null || _runtime == null || !_runtime.rememberPosition)
            {
                return;
            }

            Vector2Int position;
            if (_runtime.mode == DesktopWindowMode.CharacterWindow)
            {
                if (!_host.TryGetWindowRect(out RectInt rect) || !DesktopPlacement.IsVisible(_monitors, rect))
                {
                    //== 화면 밖 위치는 기억하지 않습니다. 다음 실행에서 보이지 않는 곳에 뜨는 것을 막습니다.
                    return;
                }

                position = rect.position;
            }
            else
            {
                Transform target = RememberedOverlayTarget;
                if (target == null)
                {
                    return;
                }

                Vector2 desktop = DesktopSpace.WorldToDesktop(target.position, TargetCamera);
                position = new Vector2Int(Mathf.RoundToInt(desktop.x), Mathf.RoundToInt(desktop.y));
            }

            int monitor = DesktopPlacement.FindNearestMonitor(_monitors, position);
            int dpi = monitor >= 0 ? _monitors[monitor].Dpi : DesktopMonitor.DefaultDpi;
            _runtime.SetPlacement(_layoutKey, _runtime.mode, position, dpi);
            _store?.MarkDirty(_runtime);
        }

        #endregion
    }
}
