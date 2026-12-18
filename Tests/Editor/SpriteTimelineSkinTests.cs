using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.Editor.SpriteAnimation;
using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 타임라인 스킨 쌍의 소유 구분을 확인합니다. 쌍마다 스프라이트 이름 앞부분과 소유 기록이 따로라 기본 쌍과 섞이지 않습니다.
    /// </summary>
    /// <remarks>시트와 타임라인 에셋은 메모리에만 만듭니다.</remarks>
    public sealed class SpriteTimelineSkinTests
    {
        #region Fields

        private readonly List<Object> _created = new List<Object>();

        #endregion

        #region Setup

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _created)
            {
                if (created != null)
                {
                    Object.DestroyImmediate(created);
                }
            }

            _created.Clear();
        }

        #endregion

        #region Tests - Skin Ownership

        [Test]
        public void SkinSpriteNames_AreSeparatedPerPair()
        {
            Assert.IsTrue(SpriteTimelineBakeTarget.OwnsSpriteName(null, "mix_c00"));
            Assert.IsFalse(SpriteTimelineBakeTarget.OwnsSpriteName(null, "@a1b2:mix_c00"));
            Assert.IsTrue(SpriteTimelineBakeTarget.OwnsSpriteName("a1b2", "@a1b2:mix_c00"));
            Assert.IsFalse(SpriteTimelineBakeTarget.OwnsSpriteName("a1b2", "@ffff:mix_c00"));
            Assert.IsFalse(SpriteTimelineBakeTarget.OwnsSpriteName("a1b2", "mix_c00"));
            Assert.AreEqual("Neko_pink_yukata", SpriteTimelineBakeTarget.SanitizeFileName("Neko pink/yukata", "x"));
        }

        [Test]
        public void SkinOwnership_IsIndependentFromDefault()
        {
            SpriteSheetAsset baseSheet = CreateSheet("base", 10f, 2);
            SpriteSheetAsset skinSheet = CreateSheet("skin", 10f, 2);
            SpriteTimelineAsset asset = ScriptableObject.CreateInstance<SpriteTimelineAsset>();
            _created.Add(asset);
            asset.Sheet = baseSheet;
            SpriteTimelineSkin skin = new SpriteTimelineSkin { id = "s1", outputSheet = skinSheet };
            asset.Skins.Add(skin);

            asset.SetOwnedOutput(baseSheet, new[] { "mix_c00" }, new[] { "mix" });
            skin.SetOwnedOutput(skinSheet, new[] { "mix_c00", "mix_c01" }, new[] { "mix" });
            Assert.IsTrue(asset.OwnsClip("mix"));
            Assert.IsTrue(skin.OwnsFrame("mix_c01"));
            Assert.IsFalse(asset.OwnsFrame("mix_c01"));

            //== 한쪽 기록을 지워도 다른 쪽은 그대로입니다.
            skin.ClearOwnedOutput();
            Assert.IsTrue(asset.OwnsClip("mix"));
            Assert.IsFalse(skin.OwnsClip("mix"));

            //== 결과 시트를 바꾸면 그 쌍의 소유는 뜻을 잃습니다.
            skin.SetOwnedOutput(skinSheet, new[] { "mix_c00" }, new[] { "mix" });
            skin.outputSheet = baseSheet;
            Assert.IsFalse(skin.OwnsClip("mix"));
            Assert.AreSame(skinSheet, new SpriteTimelineBakeTarget(asset, skin).BakedSheet);
            Assert.AreSame(baseSheet, new SpriteTimelineBakeTarget(asset, skin).Material, "재료 시트를 비우면 결과 시트");
        }

        #endregion

        #region Helpers

        //== idle(반복) 하나와 프레임 idle_0.. 을 가진 시트. 칸마다 이벤트 ev{i} 가 붙습니다.
        private SpriteSheetAsset CreateSheet(string name, float fps, int frameCount)
        {
            SpriteSheetAsset sheet = ScriptableObject.CreateInstance<SpriteSheetAsset>();
            sheet.name = name;
            _created.Add(sheet);
            SpriteClip clip = new SpriteClip { name = "idle", fps = fps, loop = true };
            for (int i = 0; i < frameCount; i++)
            {
                sheet.Frames.Add(new SpriteFrame { name = "idle_" + i });
                SpriteClipFrame clipFrame = new SpriteClipFrame { frame = "idle_" + i };
                clipFrame.events.Add(new SpriteEventKey { name = "ev" + i });
                clip.frames.Add(clipFrame);
            }

            sheet.Clips.Add(clip);
            sheet.MarkDirty();
            return sheet;
        }

        #endregion
    }
}
