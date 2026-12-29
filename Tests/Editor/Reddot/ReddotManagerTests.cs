using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;

using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// ReddotManager 의 키 만들기, 관계를 따라 오르는 합계, 켜고 끄기, ID 레드닷 정리, 구독과 Changed 알림, 묶음 알림을 확인합니다.
    /// </summary>
    /// <remarks>
    /// Log 는 정적 초기화에서 Unity 네이티브를 부르므로, 경고·오류를 남기는 경로(빈 키, 순환, 목록에 없는 키, 구독자 예외)는 여기서 다루지 않습니다.
    /// 레드닷 목록 없이 Initialize(null) 로 시작해 Resources.Load 도 부르지 않습니다.
    /// </remarks>
    public sealed class ReddotManagerTests
    {
        #region Nested Types

        private enum Weapon
        {
            Sword,
            Bow
        }

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            ResetManager();
            ReddotManager.Initialize(null);
        }

        [TearDown]
        public void TearDown()
        {
            ResetManager();
        }

        private static void ResetManager()
        {
            MethodInfo reset = typeof(ReddotManager).GetMethod("ResetStatics", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(reset, "ResetStatics 를 찾지 못했습니다.");
            reset.Invoke(null, null);
        }

        #endregion

        #region Tests - Key

        [Test]
        public void Key_FormatsIdsTheSameWay()
        {
            Assert.AreEqual("NewItem#22", ReddotManager.Key("NewItem", 22));
            Assert.AreEqual("NewItem#22", ReddotManager.Key("NewItem", 22L));
            Assert.AreEqual("NewItem#22", ReddotManager.Key("NewItem", (object)22));
            Assert.AreEqual("NewItem#22", ReddotManager.Key("NewItem", (object)22L));
            Assert.AreEqual("NewItem#22", ReddotManager.Key("NewItem", "22"));
            Assert.AreEqual("NewItem#0", ReddotManager.Key("NewItem", 0));
            Assert.AreEqual("NewItem#-7", ReddotManager.Key("NewItem", -7));
            Assert.AreEqual("NewItem#" + long.MinValue, ReddotManager.Key("NewItem", long.MinValue));
            Assert.AreEqual("NewItem#" + long.MaxValue, ReddotManager.Key("NewItem", long.MaxValue));
            Assert.AreEqual("NewItem#Sword", ReddotManager.Key("NewItem", Weapon.Sword));
            Assert.AreEqual("NewItem#1.5", ReddotManager.Key("NewItem", 1.5));
            Assert.AreEqual("NewItem", ReddotManager.Key("NewItem", null));
            Assert.AreEqual("#3", ReddotManager.Key(null, 3L));
        }

        [Test]
        public void Key_CharIdUsesCharacterCode()
        {
            //== char 는 숫자 오버로드로 가서 문자 코드로 붙습니다. object 로 넘기면 글자로 붙습니다.
            Assert.AreEqual("K#99", ReddotManager.Key("K", 'c'));
            Assert.AreEqual("K#c", ReddotManager.Key("K", (object)'c'));
        }

        #endregion

        #region Tests - Counts

        [Test]
        public void On_IdNodeCountsTowardsBaseKey()
        {
            ReddotManager.On("NewItem", 22);
            ReddotManager.On("NewItem", 23L);

            Assert.AreEqual(1, ReddotManager.GetCount("NewItem", 22));
            Assert.AreEqual(1, ReddotManager.GetCount("NewItem", (object)23));
            Assert.AreEqual(2, ReddotManager.GetCount("NewItem"));
            Assert.AreEqual(0, ReddotManager.GetSelfCount("NewItem"));
            Assert.IsTrue(ReddotManager.IsOn("NewItem", 22));
            Assert.IsTrue(ReddotManager.IsOn("NewItem"));
            Assert.IsFalse(ReddotManager.IsOn("NewItem", 24));
        }

        [Test]
        public void On_IsIdempotentAndKeepsExistingCount()
        {
            ReddotManager.SetCount("Mail", 3);
            ReddotManager.On("Mail");
            Assert.AreEqual(3, ReddotManager.GetCount("Mail"));

            ReddotManager.On("Quest");
            ReddotManager.On("Quest");
            Assert.AreEqual(1, ReddotManager.GetCount("Quest"));
        }

        [Test]
        public void Link_PropagatesAndCountsSharedAncestorOnce()
        {
            ReddotManager.Link("NewItem", "Inventory", "Hamburger");
            ReddotManager.Link("Inventory", "Hamburger");
            ReddotManager.Link("Mail", "Hamburger");

            ReddotManager.On("NewItem", 22);
            ReddotManager.SetCount("Mail", 3);

            Assert.AreEqual(1, ReddotManager.GetCount("NewItem"));
            Assert.AreEqual(1, ReddotManager.GetCount("Inventory"));
            Assert.AreEqual(4, ReddotManager.GetCount("Hamburger"));

            ReddotManager.Subtract("Mail");
            Assert.AreEqual(2, ReddotManager.GetCount("Mail"));
            Assert.AreEqual(3, ReddotManager.GetCount("Hamburger"));

            ReddotManager.Off("NewItem", 22);
            Assert.AreEqual(0, ReddotManager.GetCount("Inventory"));
            Assert.AreEqual(2, ReddotManager.GetCount("Hamburger"));
        }

        [Test]
        public void Link_AfterCountsExistRecalculatesAncestors()
        {
            ReddotManager.On("A", 1);
            ReddotManager.On("A", 2);
            ReddotManager.Link("A", "B");
            Assert.AreEqual(2, ReddotManager.GetCount("B"));

            //== 이미 조상 목록을 만든 ID 레드닷도 새 조상을 봐야 합니다.
            ReddotManager.Link("B", "C");
            Assert.AreEqual(2, ReddotManager.GetCount("C"));

            ReddotManager.On("A", 3);
            Assert.AreEqual(3, ReddotManager.GetCount("C"));

            ReddotManager.Link("D", "C");
            ReddotManager.Link("A", "D");
            ReddotManager.On("A", 4);
            Assert.AreEqual(4, ReddotManager.GetCount("C"));
            Assert.AreEqual(4, ReddotManager.GetCount("D"));
        }

        [Test]
        public void Initialize_KeepsCodeLinksAndCounts()
        {
            ReddotManager.Link("X", "Y");
            ReddotManager.SetCount("X", 2);
            ReddotManager.On("X", 5);

            ReddotManager.Initialize(null);

            Assert.AreEqual(3, ReddotManager.GetCount("Y"));
            Assert.AreEqual(3, ReddotManager.GetCount("X"));
            Assert.AreEqual(2, ReddotManager.GetSelfCount("X"));
        }

        [Test]
        public void SetCountAndAdd_ClampAtZeroAndIntMax()
        {
            ReddotManager.SetCount("Mail", -5);
            Assert.AreEqual(0, ReddotManager.GetCount("Mail"));

            ReddotManager.Add("Mail", 2);
            ReddotManager.Subtract("Mail", 10);
            Assert.AreEqual(0, ReddotManager.GetCount("Mail"));

            ReddotManager.SetCount("Mail", int.MaxValue);
            ReddotManager.Add("Mail", 5);
            Assert.AreEqual(int.MaxValue, ReddotManager.GetCount("Mail"));

            ReddotManager.SetCount("Mail", 7L, 3);
            Assert.AreEqual(3, ReddotManager.GetCount("Mail", 7));
        }

        [Test]
        public void Clear_ZeroesSubtreeAndSubtractsFromParents()
        {
            ReddotManager.Link("Inventory", "Hamburger");
            ReddotManager.Link("Mail", "Hamburger");
            ReddotManager.Link("Weapon", "Inventory");
            ReddotManager.On("Weapon", 1);
            ReddotManager.SetCount("Inventory", 2);
            ReddotManager.SetCount("Mail", 4);

            ReddotManager.Clear("Inventory");

            Assert.AreEqual(0, ReddotManager.GetCount("Inventory"));
            Assert.AreEqual(0, ReddotManager.GetCount("Weapon"));
            Assert.AreEqual(4, ReddotManager.GetCount("Hamburger"));

            ReddotManager.ClearAll();
            Assert.AreEqual(0, ReddotManager.GetCount("Hamburger"));
            Assert.AreEqual(0, ReddotManager.GetCount("Mail"));
        }

        #endregion

        #region Tests - Structure

        [Test]
        public void IdNode_IsReleasedWhenOffAndUnwatched()
        {
            ReddotManager.On("NewItem", 22);
            CollectionAssert.AreEqual(new[] { "NewItem#22" }, ReddotManager.GetChildren("NewItem"));
            CollectionAssert.AreEqual(new[] { "NewItem" }, ReddotManager.GetParents("NewItem#22"));

            ReddotManager.Off("NewItem", 22);
            CollectionAssert.IsEmpty(ReddotManager.GetChildren("NewItem"));

            //== 처음부터 Off 로 만든 ID 레드닷도 남지 않습니다.
            ReddotManager.Off("NewItem", 99);
            CollectionAssert.IsEmpty(ReddotManager.GetChildren("NewItem"));
        }

        [Test]
        public void IdNode_IsKeptWhileSubscribed()
        {
            IDisposable subscription = ReddotManager.Subscribe("NewItem#5", count => { }, false);
            ReddotManager.On("NewItem", 5);
            ReddotManager.Off("NewItem", 5);
            CollectionAssert.AreEqual(new[] { "NewItem#5" }, ReddotManager.GetChildren("NewItem"));

            subscription.Dispose();
            CollectionAssert.IsEmpty(ReddotManager.GetChildren("NewItem"));
        }

        [Test]
        public void GetRoots_ReturnsSortedNodesWithoutParents()
        {
            ReddotManager.Link("Mail", "Hamburger");
            ReddotManager.On("Shop");
            ReddotManager.On("Mail", 1);

            CollectionAssert.AreEqual(new[] { "Hamburger", "Shop" }, ReddotManager.GetRoots());
            CollectionAssert.AreEqual(new[] { "Mail" }, ReddotManager.GetChildren("Hamburger"));
            CollectionAssert.AreEqual(new[] { "Hamburger" }, ReddotManager.GetParents("Mail"));
            CollectionAssert.IsEmpty(ReddotManager.GetChildren("Unknown"));
        }

        #endregion

        #region Tests - Notify

        [Test]
        public void Subscribe_InvokesImmediatelyAndOnEveryChange()
        {
            ReddotManager.Link("Mail", "Hamburger");
            ReddotManager.SetCount("Mail", 2);

            List<int> values = new List<int>();
            IDisposable subscription = ReddotManager.Subscribe("Hamburger", values.Add);
            ReddotManager.Add("Mail");
            ReddotManager.Add("Mail", 0);
            ReddotManager.Off("Mail");
            subscription.Dispose();
            ReddotManager.On("Mail");

            CollectionAssert.AreEqual(new[] { 2, 3, 0 }, values);
        }

        [Test]
        public void Subscribe_WithoutImmediateInvoke()
        {
            List<int> values = new List<int>();
            using (ReddotManager.Subscribe("Mail", values.Add, false))
            {
                ReddotManager.On("Mail");
            }

            CollectionAssert.AreEqual(new[] { 1 }, values);
        }

        [Test]
        public void Changed_ReportsKeyAndTotal()
        {
            ReddotManager.Link("Mail", "Hamburger");
            List<string> events = new List<string>();
            Action<string, int> handler = (key, count) => events.Add(key + "=" + count);
            ReddotManager.Changed += handler;
            try
            {
                ReddotManager.SetCount("Mail", 2);
                ReddotManager.SetCount("Mail", 2);
            }
            finally
            {
                ReddotManager.Changed -= handler;
            }

            ReddotManager.SetCount("Mail", 0);
            CollectionAssert.AreEqual(new[] { "Mail=2", "Hamburger=2" }, events);
        }

        [Test]
        public void Unsubscribe_DuringNotifyStillCallsRemainingSubscribers()
        {
            List<string> calls = new List<string>();
            IDisposable second = null;
            IDisposable first = ReddotManager.Subscribe("Mail", count =>
            {
                calls.Add("first" + count);
                second.Dispose();
            }, false);
            second = ReddotManager.Subscribe("Mail", count => calls.Add("second" + count), false);
            IDisposable third = ReddotManager.Subscribe("Mail", count => calls.Add("third" + count), false);

            ReddotManager.On("Mail");
            ReddotManager.Off("Mail");

            CollectionAssert.AreEqual(new[] { "first1", "third1", "first0", "third0" }, calls);
            first.Dispose();
            third.Dispose();
        }

        [Test]
        public void Batch_NotifiesOnceWithFinalValue()
        {
            ReddotManager.Link("Mail", "Hamburger");
            ReddotManager.Link("Quest", "Hamburger");

            List<int> hamburger = new List<int>();
            List<int> quest = new List<int>();
            ReddotManager.Subscribe("Hamburger", hamburger.Add, false);
            ReddotManager.Subscribe("Quest", quest.Add, false);

            using (ReddotManager.BeginBatch())
            {
                Assert.IsTrue(ReddotManager.IsBatching);
                ReddotManager.SetCount("Mail", 3);
                ReddotManager.On("Quest");
                ReddotManager.Off("Quest");
                Assert.AreEqual(3, ReddotManager.GetCount("Hamburger"));
                CollectionAssert.IsEmpty(hamburger);
            }

            Assert.IsFalse(ReddotManager.IsBatching);
            CollectionAssert.AreEqual(new[] { 3 }, hamburger);
            CollectionAssert.IsEmpty(quest);
        }

        [Test]
        public void Batch_NestedFlushesAtOutermostAndDoubleDisposeIsIgnored()
        {
            List<int> values = new List<int>();
            ReddotManager.Subscribe("Mail", values.Add, false);

            ReddotManager.BatchScope outer = ReddotManager.BeginBatch();
            ReddotManager.BatchScope inner = ReddotManager.BeginBatch();
            ReddotManager.On("Mail");
            inner.Dispose();
            inner.Dispose();
            CollectionAssert.IsEmpty(values);

            outer.Dispose();
            outer.Dispose();
            CollectionAssert.AreEqual(new[] { 1 }, values);

            default(ReddotManager.BatchScope).Dispose();
        }

        [Test]
        public void Batch_SubscribeInsideBatchGetsFinalValueEvenIfUnchanged()
        {
            ReddotManager.On("Mail");
            List<int> values = new List<int>();
            using (ReddotManager.BeginBatch())
            {
                ReddotManager.Off("Mail");
                ReddotManager.Subscribe("Mail", values.Add);
                ReddotManager.On("Mail");
            }

            CollectionAssert.AreEqual(new[] { 0, 1 }, values);
        }

        [Test]
        public void Batch_ClearNotifiesChangedNodes()
        {
            ReddotManager.Link("Mail", "Hamburger");
            ReddotManager.SetCount("Mail", 2);
            List<string> events = new List<string>();
            Action<string, int> handler = (key, count) => events.Add(key + "=" + count);
            ReddotManager.Changed += handler;
            try
            {
                using (ReddotManager.BeginBatch())
                {
                    ReddotManager.Clear("Hamburger");
                    ReddotManager.On("Mail", 9);
                }
            }
            finally
            {
                ReddotManager.Changed -= handler;
            }

            CollectionAssert.AreEquivalent(new[] { "Mail=1", "Hamburger=1", "Mail#9=1" }, events);
        }

        #endregion
    }
}
