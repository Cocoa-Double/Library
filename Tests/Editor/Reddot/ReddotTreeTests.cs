using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;

using Cocoa.Lib.Editor.Reddot;
using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>디버거 창이 쓰는 ReddotTree 의 실행 중 트리 만들기, 경로 순회, 검색(하위 트리 일치)을 확인합니다.</summary>
    public sealed class ReddotTreeTests
    {
        #region Setup

        [SetUp]
        public void SetUp()
        {
            ResetManager();
            ReddotManager.Initialize(null);
            ReddotManager.Link("Weapon", "Inventory");
            ReddotManager.Link("Inventory", "Hamburger");
            ReddotManager.Link("Mail", "Hamburger");
            ReddotManager.Link("Weapon", "Hamburger");
            ReddotManager.On("Shop");
        }

        [TearDown]
        public void TearDown()
        {
            ResetManager();
        }

        private static void ResetManager()
        {
            typeof(ReddotManager).GetMethod("ResetStatics", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
        }

        #endregion

        #region Tests

        [Test]
        public void FromRuntime_CopiesRootsChildrenAndParents()
        {
            ReddotTree tree = ReddotTree.FromRuntime();

            CollectionAssert.AreEqual(new[] { "Hamburger", "Shop" }, tree.Roots);
            CollectionAssert.AreEqual(new[] { "Inventory", "Mail", "Weapon" }, tree.GetChildren("Hamburger"));
            CollectionAssert.AreEquivalent(new[] { "Inventory", "Hamburger" }, tree.GetParents("Weapon"));
            CollectionAssert.IsEmpty(tree.GetChildren("Unknown"));
            CollectionAssert.IsEmpty(tree.GetParents(null));
        }

        [Test]
        public void Walk_VisitsEveryPathAndStopsWhenCollapsed()
        {
            ReddotTree tree = ReddotTree.FromRuntime();
            List<string> paths = new List<string>();
            tree.Walk((key, depth, pathId) =>
            {
                paths.Add(depth + ":" + pathId);
                return key != "Inventory";
            });

            CollectionAssert.AreEqual(new[] { "0:Hamburger", "1:Hamburger/Inventory", "1:Hamburger/Mail", "1:Hamburger/Weapon", "0:Shop" }, paths);
        }

        [Test]
        public void SubtreeMatches_FindsDescendantsIgnoringCase()
        {
            ReddotTree tree = ReddotTree.FromRuntime();

            Assert.IsTrue(tree.SubtreeMatches("Hamburger", "weap"));
            Assert.IsTrue(tree.SubtreeMatches("Inventory", "WEAPON"));
            Assert.IsFalse(tree.SubtreeMatches("Shop", "mail"));
            Assert.IsTrue(tree.SubtreeMatches("Shop", string.Empty));

            //== 검색어가 바뀌면 기억한 결과를 버립니다.
            Assert.IsTrue(tree.SubtreeMatches("Hamburger", "mail"));
            Assert.IsFalse(tree.SubtreeMatches("Inventory", "mail"));
        }

        #endregion
    }
}
