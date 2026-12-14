using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.Desktop;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 데스크톱 배치 계산(가장자리 붙이기, 영역 안으로 밀기, 복원 위치, 배치 키)과 위치 기록을 확인합니다. 운영체제를 부르지 않는 순수 계산만 봅니다.
    /// </summary>
    /// <remarks>
    /// 가정한 배치: 주 모니터 1920x1080(작업 표시줄 40), 그 오른쪽에 배율 150% 인 2560x1440 모니터가 위로 180 픽셀 올라가 있습니다.
    /// </remarks>
    public sealed class DesktopPlacementTests
    {
        #region Fields

        private List<DesktopMonitor> _monitors;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _monitors = new List<DesktopMonitor>
            {
                new DesktopMonitor("primary", new RectInt(0, 0, 1920, 1080), new RectInt(0, 0, 1920, 1040), 96, true),
                new DesktopMonitor("second", new RectInt(1920, -180, 2560, 1440), new RectInt(1920, -180, 2560, 1440), 144, false),
            };
        }

        #endregion

        #region Tests

        [Test]
        public void SnapToEdges_SnapsBottomToTaskbarTop()
        {
            //== 아래 변이 작업 표시줄 위쪽(1040)에서 6 픽셀 떨어져 있으면 붙습니다.
            RectInt rect = new RectInt(500, 1040 - 200 + 6, 200, 200);
            RectInt snapped = DesktopPlacement.SnapToEdges(_monitors, rect);
            Assert.AreEqual(1040, snapped.yMax);
            Assert.AreEqual(500, snapped.x);
        }

        [Test]
        public void SnapToEdges_UsesMonitorScale()
        {
            //== 배율 150% 모니터에서는 10 * 1.5 = 15 픽셀 안이면 붙습니다.
            RectInt rect = new RectInt(1920 + 14, 300, 200, 200);
            Assert.AreEqual(1920, DesktopPlacement.SnapToEdges(_monitors, rect).x);

            RectInt far = new RectInt(1920 + 16, 300, 200, 200);
            Assert.AreEqual(1920 + 16, DesktopPlacement.SnapToEdges(_monitors, far).x);
        }

        [Test]
        public void ClampInside_KeepsRectInsideArea()
        {
            RectInt clamped = DesktopPlacement.ClampInside(new RectInt(-50, 1000, 100, 100), new RectInt(0, 0, 1920, 1040));
            Assert.AreEqual(new Vector2Int(0, 940), clamped.position);
        }

        [Test]
        public void ResolveRestore_KeepsVisibleAndMovesHidden()
        {
            RectInt visible = new RectInt(100, 100, 200, 200);
            Assert.AreEqual(visible, DesktopPlacement.ResolveRestore(_monitors, visible));

            //== 떼어 낸 모니터에 있던 위치는 주 모니터 아래 가운데로 옵니다.
            RectInt lost = new RectInt(6000, 300, 200, 200);
            RectInt restored = DesktopPlacement.ResolveRestore(_monitors, lost);
            Assert.AreEqual(new RectInt((1920 - 200) / 2, 1040 - 200, 200, 200), restored);
        }

        [Test]
        public void ResolveVisible_PushesIntoNearestMonitorWorkArea()
        {
            //== 두 번째 모니터 오른쪽 밖에 놓으면 주 모니터 기본 자리가 아니라 가까운 두 번째 모니터 안쪽 끝으로 옵니다.
            RectInt dropped = new RectInt(4480 + 50, 300, 200, 200);
            RectInt resolved = DesktopPlacement.ResolveVisible(_monitors, dropped);
            Assert.AreEqual(new RectInt(4480 - 200, 300, 200, 200), resolved);

            RectInt visible = new RectInt(100, 100, 200, 200);
            Assert.AreEqual(visible, DesktopPlacement.ResolveVisible(_monitors, visible));
        }

        [Test]
        public void BuildLayoutKey_IgnoresOrder()
        {
            List<DesktopMonitor> reversed = new List<DesktopMonitor> { _monitors[1], _monitors[0] };
            Assert.AreEqual(DesktopPlacement.BuildLayoutKey(_monitors), DesktopPlacement.BuildLayoutKey(reversed));
            Assert.AreNotEqual(DesktopPlacement.BuildLayoutKey(_monitors), DesktopPlacement.BuildLayoutKey(_monitors.GetRange(0, 1)));
        }

        [Test]
        public void Settings_PlacementIsPerLayoutAndMode()
        {
            DesktopWindowSettings settings = new DesktopWindowSettings();
            settings.SetPlacement("a", DesktopWindowMode.CharacterWindow, new Vector2Int(1, 2), 96);
            settings.SetPlacement("a", DesktopWindowMode.Overlay, new Vector2Int(3, 4), 96);
            settings.SetPlacement("a", DesktopWindowMode.CharacterWindow, new Vector2Int(5, 6), 144);

            Assert.AreEqual(2, settings.placements.Count);
            DesktopPlacementRecord record = settings.FindPlacement("a", DesktopWindowMode.CharacterWindow);
            Assert.AreEqual(5, record.x);
            Assert.AreEqual(144, record.dpi);
            Assert.IsNull(settings.FindPlacement("b", DesktopWindowMode.CharacterWindow));

            settings.mode = (DesktopWindowMode)99;
            settings.placements.Add(new DesktopPlacementRecord { layoutKey = "a", mode = (DesktopWindowMode)42 });
            settings.Sanitize();
            Assert.AreEqual(DesktopWindowMode.CharacterWindow, settings.mode);
            Assert.AreEqual(2, settings.placements.Count);

            DesktopWindowSettings clone = settings.Clone();
            clone.placements[0].x = 99;
            Assert.AreNotEqual(99, settings.placements[0].x);
        }

        #endregion
    }
}
