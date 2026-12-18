using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    public sealed partial class DesktopWindow
    {
        #region Static Fields

        private static readonly List<Renderer> RendererBuffer = new List<Renderer>();

        #endregion

        #region Fields

        private bool _hasLaidOut;

        //== 배치 완료 알림 상태. 번호는 ApplyLayout 이 루틴을 시작할 때마다 하나씩 늘고, 루틴은 자기 번호가 마지막일 때만 알립니다.
        private bool _isLayoutReady;
        private int _layoutGeneration;
        private int _finishedLayoutGeneration;

        #endregion

        #region Events - Layout

        /// <summary>창 배치(크기·위치 적용, 스타일 재적용, Overlay 기억 대상 복원)가 끝났을 때. 처음 적용, 모니터 변경, 설정 변경 모두.</summary>
        /// <remarks>
        /// 배치가 끝나기 전에 다른 배치가 시작되면(설정을 연달아 바꾸는 등) 끊긴 쪽은 알리지 않고 마지막 배치만 알립니다.
        /// 에디터 모의와 Windows 가 아닌 플랫폼에서도 같은 시점에 옵니다. 이때는 배치가 바로 끝나므로 설정을 바꾼 호출(Set 메서드 등) 안에서 옵니다.
        /// 늦게 구독했다면 IsLayoutReady 로 이미 끝났는지 확인하세요.
        /// <code>
        /// if (window.IsLayoutReady) PlaceCharacter();
        /// window.LayoutCompleted += PlaceCharacter;
        /// </code>
        /// </remarks>
        public event Action LayoutCompleted;

        #endregion

        #region Properties - Layout

        /// <summary>처음 배치가 끝났고 지금 배치 중이 아닌지. 이벤트보다 늦게 구독한 쪽이 확인합니다.</summary>
        public bool IsLayoutReady
        {
            get { return _isLayoutReady; }
        }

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
            _isLayoutReady = false;

            int generation = ++_layoutGeneration;
            Coroutine routine = StartCoroutine(LayoutRoutine(rect, overlay, generation));

            //== 실제 창이 아니면 루틴이 기다리지 않아 StartCoroutine 안에서 끝까지 돕니다. 이미 끝난(또는 알림 안에서 새 배치가 시작된) 루틴을 진행 중으로 남기지 않습니다.
            if (_finishedLayoutGeneration < generation && _layoutGeneration == generation)
            {
                _layoutRoutine = routine;
            }
        }

        private IEnumerator LayoutRoutine(RectInt rect, bool overlay, int generation)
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
            _finishedLayoutGeneration = Mathf.Max(_finishedLayoutGeneration, generation);

            //== StopCoroutine 으로 끊긴 루틴은 여기까지 오지 않습니다. 그래도 위 처리 도중 새 배치가 시작됐다면(재진입) 마지막 배치만 알리도록 번호를 한 번 더 확인합니다.
            if (generation != _layoutGeneration)
            {
                yield break;
            }

            _layoutRoutine = null;
            _isLayoutReady = true;
            NotifyLayoutCompleted();
        }

        //== 구독자 예외가 배치 흐름(첫 적용 뒤의 클릭 통과 설정, DisplayChanged 알림 등)을 끊지 않게 감쌉니다.
        private void NotifyLayoutCompleted()
        {
            try
            {
                LayoutCompleted?.Invoke();
            }
            catch (Exception exception)
            {
                Log.Error($"[DesktopWindow] LayoutCompleted 처리 중 예외.\n{exception}");
            }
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
