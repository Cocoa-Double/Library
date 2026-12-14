using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 데스크톱 픽셀, 유니티 화면 좌표, 월드 좌표 사이 변환과 모니터 정보.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 좌표계 세 가지: 데스크톱 픽셀은 주 모니터 왼쪽 위가 원점이고 y 가 아래로 커집니다(모든 모니터 공통).
    /// 유니티 화면 좌표는 이 창 클라이언트 영역 왼쪽 아래가 원점이고 y 가 위로 커집니다. 월드 좌표는 카메라로 화면 좌표와 오갑니다.
    /// </para>
    /// <para>
    /// 창 밖 데스크톱 좌표도 변환됩니다(카메라 투영을 연장). 그래서 캐릭터 창 모드에서도 "작업 표시줄 위쪽이 월드로 어디인가" 를 물을 수 있지만, 창이 움직이면 결과도 바뀝니다.
    /// Overlay 모드에서는 창이 고정이라 결과가 안정적입니다. 활성 DesktopWindow 가 있어야 하며, 없으면 창 원점을 (0, 0) 으로 봅니다.
    /// </para>
    /// <para>
    /// 에디터에서는 게임 뷰가 창이고 가짜 모니터 하나(아래 48 픽셀은 작업 표시줄)가 있다고 봅니다.
    /// </para>
    /// </remarks>
    public static class DesktopSpace
    {
        #region Properties

        /// <summary>현재 모니터 목록. 주 모니터가 맨 앞이며, 디스플레이 구성이 바뀌면 DesktopWindow 가 갱신합니다.</summary>
        public static IReadOnlyList<DesktopMonitor> Monitors
        {
            get
            {
                DesktopWindow window = DesktopWindow.Current;
                return window != null ? window.MonitorList : (IReadOnlyList<DesktopMonitor>)System.Array.Empty<DesktopMonitor>();
            }
        }

        /// <summary>모든 모니터를 감싸는 가상 데스크톱 사각형(데스크톱 픽셀).</summary>
        public static RectInt VirtualDesktop
        {
            get { return DesktopPlacement.GetVirtualBounds(Monitors); }
        }

        /// <summary>이 창 클라이언트 영역의 데스크톱 사각형.</summary>
        public static RectInt ClientRect
        {
            get { return new RectInt(GetClientOrigin(), new Vector2Int(Screen.width, Screen.height)); }
        }

        #endregion

        #region Public Methods - Screen

        /// <summary>데스크톱 픽셀 → 유니티 화면 좌표.</summary>
        public static Vector2 DesktopToScreen(Vector2 desktop)
        {
            Vector2Int origin = GetClientOrigin();
            return new Vector2(desktop.x - origin.x, Screen.height - (desktop.y - origin.y));
        }

        /// <summary>유니티 화면 좌표 → 데스크톱 픽셀.</summary>
        public static Vector2 ScreenToDesktop(Vector2 screen)
        {
            Vector2Int origin = GetClientOrigin();
            return new Vector2(origin.x + screen.x, origin.y + (Screen.height - screen.y));
        }

        #endregion

        #region Public Methods - World

        /// <summary>
        /// 데스크톱 픽셀 → 월드 좌표. 카메라에서 그 픽셀로 쏜 광선이 z = worldZ 평면과 만나는 점입니다(직교·원근 모두).
        /// </summary>
        /// <param name="camera">비우면 활성 DesktopWindow 의 카메라, 그것도 없으면 Camera.main.</param>
        public static Vector3 DesktopToWorld(Vector2 desktop, float worldZ = 0f, Camera camera = null)
        {
            return ScreenToWorld(DesktopToScreen(desktop), worldZ, camera);
        }

        /// <summary>월드 좌표 → 데스크톱 픽셀.</summary>
        public static Vector2 WorldToDesktop(Vector3 world, Camera camera = null)
        {
            camera = ResolveCamera(camera);
            if (camera == null)
            {
                return Vector2.zero;
            }

            Vector3 screen = camera.WorldToScreenPoint(world);
            return ScreenToDesktop(screen);
        }

        /// <summary>유니티 화면 좌표 → z = worldZ 평면 위 월드 좌표.</summary>
        public static Vector3 ScreenToWorld(Vector2 screen, float worldZ = 0f, Camera camera = null)
        {
            camera = ResolveCamera(camera);
            if (camera == null)
            {
                return new Vector3(screen.x, screen.y, worldZ);
            }

            Ray ray = camera.ScreenPointToRay(new Vector3(screen.x, screen.y, 0f));
            Plane plane = new Plane(Vector3.forward, new Vector3(0f, 0f, worldZ));
            if (plane.Raycast(ray, out float distance))
            {
                return ray.GetPoint(distance);
            }

            //== 카메라가 평면과 나란하면 교차점이 없습니다. 카메라 앞 가까운 거리로 대신합니다.
            Vector3 fallback = camera.ScreenToWorldPoint(new Vector3(screen.x, screen.y, Mathf.Abs(camera.transform.position.z - worldZ)));
            fallback.z = worldZ;
            return fallback;
        }

        /// <summary>
        /// 데스크톱 사각형 → z = worldZ 평면 위 월드 사각형. yMin 이 아래쪽입니다.
        /// </summary>
        public static Rect DesktopRectToWorld(RectInt rect, float worldZ = 0f, Camera camera = null)
        {
            //== 데스크톱 y 는 아래로 커지므로 yMax(아래쪽)가 월드에서는 아래쪽입니다.
            Vector3 bottomLeft = DesktopToWorld(new Vector2(rect.xMin, rect.yMax), worldZ, camera);
            Vector3 topRight = DesktopToWorld(new Vector2(rect.xMax, rect.yMin), worldZ, camera);
            return Rect.MinMaxRect(Mathf.Min(bottomLeft.x, topRight.x), Mathf.Min(bottomLeft.y, topRight.y), Mathf.Max(bottomLeft.x, topRight.x), Mathf.Max(bottomLeft.y, topRight.y));
        }

        /// <summary>모니터 작업 영역의 월드 사각형. yMin 이 작업 표시줄 위쪽(아래에 있을 때)이라 캐릭터를 "바닥" 에 세울 때 씁니다.</summary>
        public static Rect GetWorkAreaWorld(DesktopMonitor monitor, float worldZ = 0f, Camera camera = null)
        {
            return DesktopRectToWorld(monitor.WorkArea, worldZ, camera);
        }

        /// <summary>모니터 전체의 월드 사각형.</summary>
        public static Rect GetBoundsWorld(DesktopMonitor monitor, float worldZ = 0f, Camera camera = null)
        {
            return DesktopRectToWorld(monitor.Bounds, worldZ, camera);
        }

        #endregion

        #region Public Methods - Monitors

        /// <summary>데스크톱 지점을 담은 모니터. 어느 모니터에도 없으면 가장 가까운 모니터입니다. 모니터 정보가 없으면 false.</summary>
        public static bool TryGetMonitorAt(Vector2 desktop, out DesktopMonitor monitor)
        {
            IReadOnlyList<DesktopMonitor> monitors = Monitors;
            int index = DesktopPlacement.FindNearestMonitor(monitors, desktop);
            monitor = index >= 0 ? monitors[index] : default;
            return index >= 0;
        }

        /// <summary>월드 지점이 보이는 모니터.</summary>
        public static bool TryGetMonitorAtWorld(Vector3 world, out DesktopMonitor monitor, Camera camera = null)
        {
            return TryGetMonitorAt(WorldToDesktop(world, camera), out monitor);
        }

        /// <summary>이 창이 가장 많이 걸친 모니터.</summary>
        public static bool TryGetWindowMonitor(out DesktopMonitor monitor)
        {
            IReadOnlyList<DesktopMonitor> monitors = Monitors;
            int index = DesktopPlacement.FindDominantMonitor(monitors, ClientRect);
            monitor = index >= 0 ? monitors[index] : default;
            return index >= 0;
        }

        /// <summary>현재 커서의 데스크톱 좌표. 창이 클릭 통과 중이어도 정확합니다.</summary>
        public static bool TryGetCursor(out Vector2Int desktop)
        {
            DesktopWindow window = DesktopWindow.Current;
            if (window != null && window.Host != null)
            {
                return window.Host.TryGetCursor(out desktop);
            }

            desktop = default;
            return false;
        }

        #endregion

        #region Private Methods

        private static Vector2Int GetClientOrigin()
        {
            DesktopWindow window = DesktopWindow.Current;
            if (window != null && window.Host != null && window.Host.TryGetClientOrigin(out Vector2Int origin))
            {
                return origin;
            }

            return Vector2Int.zero;
        }

        private static Camera ResolveCamera(Camera camera)
        {
            if (camera != null)
            {
                return camera;
            }

            DesktopWindow window = DesktopWindow.Current;
            return window != null && window.TargetCamera != null ? window.TargetCamera : Camera.main;
        }

        #endregion
    }
}
