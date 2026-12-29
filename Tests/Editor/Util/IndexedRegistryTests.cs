using System;
using System.Collections.Generic;
using NUnit.Framework;

using Cocoa.Lib.Collection;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>IndexedRegistry 의 O(1) 등록·해제(번호 유지), 순회 중 등록·해제, 예외 격리를 확인합니다.</summary>
    public sealed class IndexedRegistryTests
    {
        #region Nested Types

        private sealed class Item
        {
            public readonly string Name;
            public int Index = -1;

            public Item(string name)
            {
                Name = name;
            }
        }

        #endregion

        #region Helpers

        private static IndexedRegistry<Item> Create()
        {
            return new IndexedRegistry<Item>(item => item.Index, (item, index) => item.Index = index);
        }

        private static void AssertIndices(IndexedRegistry<Item> registry, params Item[] items)
        {
            List<Item> visited = new List<Item>();
            registry.ForEach((item, list) => list.Add(item), visited);
            CollectionAssert.AreEquivalent(items, visited);
            for (int i = 0; i < visited.Count; i++)
            {
                Assert.AreEqual(i, visited[i].Index, visited[i].Name);
            }
        }

        #endregion

        #region Tests

        [Test]
        public void AddRemove_SwapRemoveKeepsIndices()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a"), b = new Item("b"), c = new Item("c");

            Assert.IsTrue(registry.Add(a));
            Assert.IsTrue(registry.Add(b));
            Assert.IsTrue(registry.Add(c));
            Assert.IsFalse(registry.Add(b));
            Assert.IsFalse(registry.Add(null));

            Assert.IsTrue(registry.Remove(a));
            Assert.AreEqual(-1, a.Index);
            Assert.AreEqual(0, c.Index);
            Assert.IsFalse(registry.Remove(a));
            Assert.AreEqual(2, registry.Count);
            AssertIndices(registry, c, b);
        }

        [Test]
        public void Add_StaleIndex_RegistersAgain()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a") { Index = 5 };
            Item b = new Item("b");
            registry.Add(b);
            a.Index = 0;

            Assert.IsFalse(registry.Contains(a));
            Assert.IsTrue(registry.Add(a));
            Assert.AreEqual(1, a.Index);
        }

        [Test]
        public void ForEach_RemoveAndAddDuringIteration()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a"), b = new Item("b"), c = new Item("c"), d = new Item("d");
            registry.Add(a);
            registry.Add(b);
            registry.Add(c);

            List<string> visited = new List<string>();
            registry.ForEach((item, list) =>
            {
                list.Add(item.Name);
                if (item == a)
                {
                    registry.Remove(c);
                    registry.Remove(a);
                    registry.Add(d);
                }
            }, visited);

            CollectionAssert.AreEqual(new[] { "a", "b" }, visited);
            Assert.AreEqual(2, registry.Count);
            AssertIndices(registry, b, d);
        }

        [Test]
        public void ForEachSnapshot_VisitsCopyAndIsolatesExceptions()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a"), b = new Item("b"), c = new Item("c");
            registry.Add(a);
            registry.Add(b);
            registry.Add(c);

            List<string> visited = new List<string>();
            List<string> errors = new List<string>();
            registry.ForEachSnapshot((item, list) =>
            {
                list.Add(item.Name);
                if (item == a)
                {
                    registry.Remove(c);
                    throw new InvalidOperationException("a");
                }
            }, visited, (item, exception) => errors.Add(item.Name + ":" + exception.Message));

            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, visited);
            CollectionAssert.AreEqual(new[] { "a:a" }, errors);
            AssertIndices(registry, a, b);
        }

        [Test]
        public void ForEachSnapshot_Nested_UsesSeparateBuffer()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a"), b = new Item("b");
            registry.Add(a);
            registry.Add(b);

            List<string> visited = new List<string>();
            registry.ForEachSnapshot((outer, list) =>
            {
                registry.ForEachSnapshot((inner, innerList) => innerList.Add(outer.Name + inner.Name), list);
            }, visited);

            CollectionAssert.AreEqual(new[] { "aa", "ab", "ba", "bb" }, visited);
        }

        [Test]
        public void Clear_ResetsIndices()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a");
            registry.Add(a);

            registry.Clear();

            Assert.AreEqual(-1, a.Index);
            Assert.AreEqual(0, registry.Count);
        }

        [Test]
        public void Clear_DuringForEach_SkipsRestAndEmptiesAfterLoop()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a"), b = new Item("b"), c = new Item("c");
            registry.Add(a);
            registry.Add(b);
            registry.Add(c);
            List<string> visited = new List<string>();
            List<Exception> errors = new List<Exception>();

            registry.ForEach((item, list) =>
            {
                list.Add(item.Name);
                if (item == a)
                {
                    registry.Clear();
                    registry.Add(new Item("late"));
                }
            }, visited, (item, exception) => errors.Add(exception));

            CollectionAssert.IsEmpty(errors);
            CollectionAssert.AreEqual(new[] { "a" }, visited);
            Assert.AreEqual(-1, b.Index);
            Assert.AreEqual(-1, c.Index);
            Assert.AreEqual(1, registry.Count);
            visited.Clear();
            registry.ForEach((item, list) => list.Add(item.Name), visited);
            CollectionAssert.AreEqual(new[] { "late" }, visited);
        }

        [Test]
        public void Clear_DuringForEachSnapshot_LeavesRegistryEmpty()
        {
            IndexedRegistry<Item> registry = Create();
            Item a = new Item("a"), b = new Item("b");
            registry.Add(a);
            registry.Add(b);
            List<Exception> errors = new List<Exception>();

            registry.ForEachSnapshot((item, r) => r.Clear(), registry, (item, exception) => errors.Add(exception));

            CollectionAssert.IsEmpty(errors);
            Assert.AreEqual(0, registry.Count);
            Assert.AreEqual(-1, a.Index);
            Assert.AreEqual(-1, b.Index);
        }

        #endregion
    }
}
