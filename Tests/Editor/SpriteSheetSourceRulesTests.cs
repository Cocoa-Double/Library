using System.Collections.Generic;
using NUnit.Framework;

using Cocoa.Lib.Editor.SpriteAnimation;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 시트 하나에 여러 원본을 합칠 때의 순수 규칙(SpriteSheetSourceRules)을 확인합니다. 에셋을 만들지 않습니다.
    /// </summary>
    public sealed class SpriteSheetSourceRulesTests
    {
        #region Tests

        [Test]
        public void FrameConflict_NamesBothSources()
        {
            string[] labels = { "원본 1 (JSON 'a.json')", "원본 2 (JSON 'b.json')" };
            IList<string>[] names = { new[] { "idle_0", "idle_1" }, new[] { "walk_0", "idle_1" } };
            string error = SpriteSheetSourceRules.FindFrameConflict(labels, names);
            Assert.IsNotNull(error);
            StringAssert.Contains("'idle_1'", error);
            StringAssert.Contains(labels[0], error);
            StringAssert.Contains(labels[1], error);
        }

        [Test]
        public void FrameConflict_IgnoresDuplicatesInsideOneSource()
        {
            string[] labels = { "원본 1", "원본 2" };
            IList<string>[] names = { new[] { "a", "a" }, new[] { "b" } };
            Assert.IsNull(SpriteSheetSourceRules.FindFrameConflict(labels, names));
        }

        [Test]
        public void FrameConflict_ComparesSpriteNames()
        {
            //== 스프라이트 이름은 '/' 를 '.' 로 바꾼 것이라 "run/a" 와 "run.a" 도 겹칩니다.
            string[] labels = { "원본 1", "원본 2" };
            IList<string>[] names = { new[] { "run/a" }, new[] { "run.a" } };
            StringAssert.Contains("'run.a'", SpriteSheetSourceRules.FindFrameConflict(labels, names));
        }

        [Test]
        public void ClipConflict_NamesBothSources()
        {
            string[] labels = { "원본 1", "원본 2", "원본 3" };
            IList<string>[] names = { new[] { "idle" }, new[] { "walk" }, new[] { "jump", "walk" } };
            string error = SpriteSheetSourceRules.FindClipConflict(labels, names);
            StringAssert.Contains("'walk'", error);
            StringAssert.Contains("원본 2", error);
            StringAssert.Contains("원본 3", error);
        }

        [Test]
        public void Vanished_OnlyNamesNoSourceProducesAnyMore()
        {
            //== 원본 1 의 태그 walk 가 사라졌고, 원본 2 의 hang 은 그대로입니다. 원본 2 의 애니메이션은 지울 후보가 아닙니다.
            IEnumerable<string>[] previous = { new[] { "idle", "walk" }, new[] { "hang" } };
            HashSet<string> current = new HashSet<string> { "idle", "hang" };
            CollectionAssert.AreEqual(new[] { "walk" }, SpriteSheetSourceRules.FindVanished(previous, current));
        }

        [Test]
        public void Vanished_NameMovedToOtherSource_IsKept()
        {
            IEnumerable<string>[] previous = { new[] { "idle", "walk" }, null, new string[0] };
            HashSet<string> current = new HashSet<string> { "idle", "walk" };
            CollectionAssert.IsEmpty(SpriteSheetSourceRules.FindVanished(previous, current));
        }

        [Test]
        public void RelatedPaths_AreRelativeToJson_WithoutSelfAndDuplicates()
        {
            List<string> resolved = SpriteSheetSourceRules.ResolveRelatedPaths(
                "Assets/Art/sheet-0.json",
                new[] { "sheet-0.json", "sheet-1.json", "./sheet-1.json", "../Other/x.json", "Assets/Shared/y.json", "" });
            CollectionAssert.AreEqual(new[] { "Assets/Art/sheet-1.json", "Assets/Other/x.json", "Assets/Shared/y.json" }, resolved);
        }

        #endregion
    }
}
