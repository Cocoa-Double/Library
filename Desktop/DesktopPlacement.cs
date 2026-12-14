using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 데스크톱 픽셀 사각형을 모니터에 맞추는 순수 계산 모음. 운영체제를 부르지 않아 에디터와 테스트에서 그대로 쓸 수 있습니다.
    /// </summary>
    /// <remarks>모든 사각형은 데스크톱 픽셀(왼쪽 위 원점, y 아래로)입니다.</remarks>
    public static class DesktopPlacement
    {
        #region Constants

        /// <summary>배율 100% 에서 가장자리에 붙는 거리(픽셀). 실제 거리는 모니터 배율을 곱합니다.</summary>
        public const int DefaultSnapDistance = 10;

        /// <summary>창이 이만큼(픽셀)도 보이지 않으면 화면 밖으로 나간 것으로 봅니다.</summary>
        public const int MinVisiblePixels = 32;

        #endregion

        #region Public Methods - Layout

        /// <summary>
        /// 모니터 배치를 나타내는 키. 모니터 순서와 무관하게 같은 배치면 같은 키가 나옵니다.
        /// </summary>
        /// <remarks>장치 이름은 드라이버 갱신이나 포트 변경으로 바뀌기도 해 넣지 않고, 사각형과 DPI 만 씁니다.</remarks>
        public static string BuildLayoutKey(IReadOnlyList<DesktopMonitor> monitors)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return "none";
            }

            List<string> parts = new List<string>(monitors.Count);
            for (int i = 0; i < monitors.Count; i++)
            {
                RectInt bounds = monitors[i].Bounds;
                parts.Add($"{bounds.x},{bounds.y},{bounds.width}x{bounds.height}@{monitors[i].Dpi}");
            }

            parts.Sort(System.StringComparer.Ordinal);
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append('|');
                }

                builder.Append(parts[i]);
            }

            return builder.ToString();
        }

        /// <summary>모든 모니터를 감싸는 사각형.</summary>
        public static RectInt GetVirtualBounds(IReadOnlyList<DesktopMonitor> monitors)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return new RectInt(0, 0, 0, 0);
            }

            int xMin = int.MaxValue, yMin = int.MaxValue, xMax = int.MinValue, yMax = int.MinValue;
            for (int i = 0; i < monitors.Count; i++)
            {
                RectInt bounds = monitors[i].Bounds;
                xMin = Mathf.Min(xMin, bounds.xMin);
                yMin = Mathf.Min(yMin, bounds.yMin);
                xMax = Mathf.Max(xMax, bounds.xMax);
                yMax = Mathf.Max(yMax, bounds.yMax);
            }

            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        #endregion

        #region Public Methods - Monitor Lookup

        /// <summary>두 사각형이 겹치는 넓이.</summary>
        public static long IntersectionArea(RectInt a, RectInt b)
        {
            int width = Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin);
            int height = Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin);
            return width > 0 && height > 0 ? (long)width * height : 0;
        }

        /// <summary>
        /// 사각형과 가장 많이 겹치는 모니터의 번호. 어느 모니터와도 겹치지 않으면 중심에서 가장 가까운 모니터, 모니터가 없으면 -1 입니다.
        /// </summary>
        public static int FindDominantMonitor(IReadOnlyList<DesktopMonitor> monitors, RectInt rect)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return -1;
            }

            int best = -1;
            long bestArea = 0;
            for (int i = 0; i < monitors.Count; i++)
            {
                long area = IntersectionArea(monitors[i].Bounds, rect);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = i;
                }
            }

            return best >= 0 ? best : FindNearestMonitor(monitors, rect.center);
        }

        /// <summary>점을 담은 모니터, 없으면 가장 가까운 모니터의 번호. 모니터가 없으면 -1 입니다.</summary>
        public static int FindNearestMonitor(IReadOnlyList<DesktopMonitor> monitors, Vector2 point)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return -1;
            }

            int best = 0;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < monitors.Count; i++)
            {
                RectInt bounds = monitors[i].Bounds;
                float dx = Mathf.Max(bounds.xMin - point.x, 0f, point.x - bounds.xMax);
                float dy = Mathf.Max(bounds.yMin - point.y, 0f, point.y - bounds.yMax);
                float distance = dx * dx + dy * dy;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            return best;
        }

        /// <summary>주 모니터 번호. 표시가 없으면 0 입니다.</summary>
        public static int FindPrimaryMonitor(IReadOnlyList<DesktopMonitor> monitors)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return -1;
            }

            for (int i = 0; i < monitors.Count; i++)
            {
                if (monitors[i].IsPrimary)
                {
                    return i;
                }
            }

            return 0;
        }

        /// <summary>사각형이 어느 모니터에서든 MinVisiblePixels 이상 가로·세로로 보이는지.</summary>
        public static bool IsVisible(IReadOnlyList<DesktopMonitor> monitors, RectInt rect)
        {
            if (monitors == null)
            {
                return false;
            }

            int minimum = Mathf.Min(MinVisiblePixels, Mathf.Max(1, rect.width), Mathf.Max(1, rect.height));
            for (int i = 0; i < monitors.Count; i++)
            {
                RectInt bounds = monitors[i].Bounds;
                int width = Mathf.Min(bounds.xMax, rect.xMax) - Mathf.Max(bounds.xMin, rect.xMin);
                int height = Mathf.Min(bounds.yMax, rect.yMax) - Mathf.Max(bounds.yMin, rect.yMin);
                if (width >= minimum && height >= minimum)
                {
                    return true;
                }
            }

            return false;
        }

        #endregion

        #region Public Methods - Fit

        /// <summary>
        /// 사각형을 영역 안으로 밀어 넣습니다. 영역보다 크면 왼쪽 위를 맞춥니다.
        /// </summary>
        public static RectInt ClampInside(RectInt rect, RectInt area)
        {
            int x = rect.width >= area.width ? area.xMin : Mathf.Clamp(rect.x, area.xMin, area.xMax - rect.width);
            int y = rect.height >= area.height ? area.yMin : Mathf.Clamp(rect.y, area.yMin, area.yMax - rect.height);
            return new RectInt(x, y, rect.width, rect.height);
        }

        /// <summary>
        /// 사각형이 걸친 모니터(가장 많이 겹치는 것)의 전체 경계와 작업 영역 경계 중 distance 안에 있는 가장 가까운 경계에 붙입니다.
        /// </summary>
        /// <param name="distance">배율 100% 기준 거리. 모니터 DPI 에 맞춰 늘어납니다. 0 이하면 DefaultSnapDistance 입니다.</param>
        /// <remarks>작업 영역 아래 경계는 보통 작업 표시줄 위쪽이라, 캐릭터를 작업 표시줄 위에 "세우는" 데 씁니다.</remarks>
        public static RectInt SnapToEdges(IReadOnlyList<DesktopMonitor> monitors, RectInt rect, int distance = 0)
        {
            int index = FindDominantMonitor(monitors, rect);
            if (index < 0)
            {
                return rect;
            }

            DesktopMonitor monitor = monitors[index];
            int scaled = Mathf.RoundToInt((distance > 0 ? distance : DefaultSnapDistance) * monitor.Scale);

            int x = SnapAxis(rect.xMin, rect.xMax, monitor.Bounds.xMin, monitor.Bounds.xMax, monitor.WorkArea.xMin, monitor.WorkArea.xMax, scaled);
            int y = SnapAxis(rect.yMin, rect.yMax, monitor.Bounds.yMin, monitor.Bounds.yMax, monitor.WorkArea.yMin, monitor.WorkArea.yMax, scaled);
            return new RectInt(x, y, rect.width, rect.height);
        }

        /// <summary>
        /// 복원할 사각형을 정합니다. 기억한 위치가 보이면 그대로(가상 데스크톱 안으로만 밀어 넣고), 아니면 가장 많이 겹치는 모니터 작업 영역 안으로, 그것도 없으면 주 모니터 작업 영역 아래 가운데로 둡니다.
        /// </summary>
        public static RectInt ResolveRestore(IReadOnlyList<DesktopMonitor> monitors, RectInt saved)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return saved;
            }

            if (IsVisible(monitors, saved))
            {
                return saved;
            }

            int index = FindDominantMonitor(monitors, saved);
            if (index >= 0 && IntersectionArea(monitors[index].Bounds, saved) > 0)
            {
                return ClampInside(saved, monitors[index].WorkArea);
            }

            return GetDefaultRect(monitors, saved.size);
        }

        /// <summary>
        /// 사각형이 보이면 그대로, 아니면 가장 많이 겹치는 모니터(겹치는 모니터가 없으면 가장 가까운 모니터)의 작업 영역 안으로 밀어 넣습니다.
        /// </summary>
        /// <remarks>끌어 놓은 자리를 바로잡을 때 씁니다. ResolveRestore 와 달리 주 모니터 기본 자리로 날려 보내지 않아, 사용자가 놓은 곳 가까이에 남습니다.</remarks>
        public static RectInt ResolveVisible(IReadOnlyList<DesktopMonitor> monitors, RectInt rect)
        {
            if (monitors == null || monitors.Count == 0 || IsVisible(monitors, rect))
            {
                return rect;
            }

            int index = FindDominantMonitor(monitors, rect);
            return index >= 0 ? ClampInside(rect, monitors[index].WorkArea) : rect;
        }

        /// <summary>주 모니터 작업 영역 아래 가운데에 놓은 사각형. 처음 실행할 때 쓰는 자리입니다.</summary>
        public static RectInt GetDefaultRect(IReadOnlyList<DesktopMonitor> monitors, Vector2Int size)
        {
            int primary = FindPrimaryMonitor(monitors);
            if (primary < 0)
            {
                return new RectInt(Vector2Int.zero, size);
            }

            RectInt work = monitors[primary].WorkArea;
            return ClampInside(new RectInt(work.x + (work.width - size.x) / 2, work.yMax - size.y, size.x, size.y), work);
        }

        #endregion

        #region Private Methods

        //== 한 축에서 시작·끝 변을 전체 경계와 작업 영역 경계 네 개 후보에 대 보고, distance 안에서 가장 가까운 것에 맞춘 시작 좌표를 돌려줍니다.
        private static int SnapAxis(int min, int max, int boundsMin, int boundsMax, int workMin, int workMax, int distance)
        {
            int size = max - min;
            int best = min;
            int bestDistance = distance + 1;

            TrySnap(min, boundsMin, 0, ref best, ref bestDistance);
            TrySnap(min, workMin, 0, ref best, ref bestDistance);
            TrySnap(max, boundsMax, size, ref best, ref bestDistance);
            TrySnap(max, workMax, size, ref best, ref bestDistance);
            return best;
        }

        private static void TrySnap(int edge, int target, int offset, ref int best, ref int bestDistance)
        {
            int distance = Mathf.Abs(edge - target);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = target - offset;
            }
        }

        #endregion
    }
}
