using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.Editor.SpriteAnimation;
using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 변형 에셋의 색 바꾸기 규칙 계산(SpriteColorSwap)을 확인합니다. 프레임 이름 패턴, 피벗 기준 포함·제외 영역, 대응표와 허용 오차, 알파 유지.
    /// </summary>
    public sealed class SpriteColorSwapTests
    {
        #region Tests - Color Swap

        [Test]
        public void MatchesFrame_SupportsGlobListAndExclusion()
        {
            Assert.IsTrue(SpriteColorSwap.MatchesFrame(null, "idle_00"));
            Assert.IsTrue(SpriteColorSwap.MatchesFrame("idle_*, walk_*", "walk_03"));
            Assert.IsFalse(SpriteColorSwap.MatchesFrame("idle_*, walk_*", "hang_00"));
            Assert.IsTrue(SpriteColorSwap.MatchesFrame("!hang_*", "idle_00"));
            Assert.IsFalse(SpriteColorSwap.MatchesFrame("*, !hang_*", "hang_02"));
            Assert.IsTrue(SpriteColorSwap.MatchesFrame("idle_0?", "idle_07"));
            Assert.IsFalse(SpriteColorSwap.MatchesFrame("idle_0?", "idle_10"));
        }

        [Test]
        public void InRegions_IncludeAndExcludeArePivotRelative()
        {
            List<SpriteColorRegion> regions = new List<SpriteColorRegion>
            {
                new SpriteColorRegion { exclude = false, rect = new RectInt(-10, 0, 20, 60) },
                new SpriteColorRegion { exclude = true, rect = new RectInt(-10, 40, 20, 20) },
                new SpriteColorRegion { exclude = true, rect = new RectInt(0, 0, 5, 5), frameFilter = "side_*" },
            };

            Assert.IsTrue(SpriteColorSwap.InRegions(regions, "front_00", 0.5f, 10.5f));
            Assert.IsFalse(SpriteColorSwap.InRegions(regions, "front_00", 0.5f, 45.5f), "제외 영역(머리) 안");
            Assert.IsFalse(SpriteColorSwap.InRegions(regions, "front_00", 12.5f, 10.5f), "포함 영역 밖");
            Assert.IsTrue(SpriteColorSwap.InRegions(regions, "front_00", 2.5f, 2.5f), "다른 프레임용 제외 영역은 무시");
            Assert.IsFalse(SpriteColorSwap.InRegions(regions, "side_00", 2.5f, 2.5f));
            Assert.IsTrue(SpriteColorSwap.InRegions(null, "x", 999f, 999f));
        }

        [Test]
        public void Apply_ChangesOnlyMappedColorsInRegion_AndKeepsAlpha()
        {
            Color32 sleeve = new Color32(0x7c, 0xb4, 0xd2, 255);
            Color32 hair = new Color32(0x4f, 0x74, 0xa6, 200);
            Color32 pink = new Color32(0xf2, 0xa0, 0xc0, 255);
            SpriteColorSwapRule rule = new SpriteColorSwapRule
            {
                colors = new List<SpriteColorPair>
                {
                    new SpriteColorPair { from = sleeve, to = pink },
                    new SpriteColorPair { from = hair, to = pink },
                },
                regions = new List<SpriteColorRegion> { new SpriteColorRegion { exclude = true, rect = new RectInt(-2, 2, 4, 2) } },
            };

            //== 4x4, 피벗 (2, 0). 위 두 줄(y 2~3)은 제외 영역이라 머리카락 색이 남아야 합니다.
            Color32[] pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = i / 4 >= 2 ? hair : sleeve;
            }

            pixels[0] = new Color32(1, 2, 3, 255);
            pixels[1] = new Color32(sleeve.r, sleeve.g, sleeve.b, 0);
            int changed = SpriteColorSwap.Apply(new List<SpriteColorSwapRule> { rule }, "idle_00", pixels, 4, 4, new Vector2(2f, 0f));

            Assert.AreEqual(6, changed);
            Assert.AreEqual(new Color32(1, 2, 3, 255), pixels[0], "대응표에 없는 색");
            Assert.AreEqual(0, pixels[1].a, "완전히 투명한 픽셀은 건너뜀");
            Assert.AreEqual(pink.r, pixels[2].r);
            Assert.AreEqual(hair, pixels[12], "제외 영역");
            Assert.AreEqual(hair.a, pixels[12].a);
        }

        [Test]
        public void IncludeRegionForOtherFrames_DoesNotWidenToWholeFrame()
        {
            //== 포함 영역이 정면 프레임에만 쓰이면, 측면 프레임은 프레임 전체로 넓어지지 않고 아예 대상이 아닙니다.
            Color32 sleeve = new Color32(0x7c, 0xb4, 0xd2, 255);
            SpriteColorSwapRule rule = new SpriteColorSwapRule
            {
                colors = new List<SpriteColorPair> { new SpriteColorPair { from = sleeve, to = new Color32(255, 0, 0, 255) } },
                regions = new List<SpriteColorRegion> { new SpriteColorRegion { rect = new RectInt(-10, -10, 20, 20), frameFilter = "front_*" } },
            };

            List<SpriteColorRegion> regions = rule.regions;
            Assert.IsTrue(SpriteColorSwap.InRegions(regions, "front_00", 0.5f, 0.5f));
            Assert.IsFalse(SpriteColorSwap.InRegions(regions, "side_00", 0.5f, 0.5f));

            Color32[] front = { sleeve };
            Color32[] side = { sleeve };
            List<SpriteColorSwapRule> rules = new List<SpriteColorSwapRule> { rule };
            Assert.AreEqual(1, SpriteColorSwap.Apply(rules, "front_00", front, 1, 1, Vector2.zero));
            Assert.AreEqual(0, SpriteColorSwap.Apply(rules, "side_00", side, 1, 1, Vector2.zero));
            Assert.AreEqual(sleeve, side[0]);
        }

        [Test]
        public void Apply_ToleranceAndRuleOrder()
        {
            Color32 near = new Color32(100, 100, 100, 128);
            SpriteColorSwapRule exact = new SpriteColorSwapRule { colors = new List<SpriteColorPair> { new SpriteColorPair { from = new Color32(102, 100, 100, 255), to = new Color32(255, 0, 0, 255) } } };
            SpriteColorSwapRule loose = new SpriteColorSwapRule { tolerance = 2, colors = new List<SpriteColorPair> { new SpriteColorPair { from = new Color32(102, 100, 100, 255), to = new Color32(0, 255, 0, 255) } } };
            Color32[] pixels = { near };
            SpriteColorSwap.Apply(new List<SpriteColorSwapRule> { exact, loose }, "f", pixels, 1, 1, Vector2.zero);
            Assert.AreEqual(new Color32(0, 255, 0, 128), pixels[0]);

            Assert.IsTrue(SpriteColorSwap.TryParseHex("#7cb4d2", out Color32 parsed));
            Assert.AreEqual("7cb4d2", SpriteColorSwap.ToHex(parsed));
        }

        #endregion
    }
}
