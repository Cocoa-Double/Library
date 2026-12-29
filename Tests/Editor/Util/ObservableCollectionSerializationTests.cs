using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

using Cocoa.Lib.Collection;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>관찰 컬렉션과 직렬화 컬렉션이 직렬화 콜백으로 내용과 순서를 되살리고, 백킹 필드 이름(_serialized)이 그대로인지 확인합니다.</summary>
    public sealed class ObservableCollectionSerializationTests
    {
        #region Tests

        [Test]
        public void Queue_RoundTripKeepsOrderWithoutEvents()
        {
            UniObservableQueue<int> queue = new UniObservableQueue<int>(new[] { 1, 2, 3 });
            queue.OnBeforeSerialize();
            queue.Dequeue();
            queue.Dequeue();

            int events = 0;
            queue.ItemAdded += _ => events++;
            queue.OnAfterDeserialize();

            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, queue.ToArray());
            Assert.AreEqual(0, events);
        }

        [Test]
        public void Stack_RoundTripKeepsTop()
        {
            UniObservableStack<int> stack = new UniObservableStack<int>();
            stack.Push(1);
            stack.Push(2);
            stack.Push(3);
            stack.OnBeforeSerialize();
            stack.Clear();
            stack.OnAfterDeserialize();

            Assert.AreEqual(3, stack.Peek());
            CollectionAssert.AreEqual(new[] { 3, 2, 1 }, stack.ToArray());
        }

        [Test]
        public void HashSets_RoundTrip()
        {
            UniObservableHashSet<string> observable = new UniObservableHashSet<string> { "a", "b" };
            observable.OnBeforeSerialize();
            observable.Clear();
            observable.OnAfterDeserialize();
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, new List<string>(observable));

            UniHashSet<string> plain = new UniHashSet<string> { "x" };
            plain.OnBeforeSerialize();
            plain.Clear();
            plain.OnAfterDeserialize();
            CollectionAssert.AreEquivalent(new[] { "x" }, new List<string>(plain));
        }

        [Test]
        public void Dictionaries_RoundTrip()
        {
            UniObservableDictionary<string, int> observable = new UniObservableDictionary<string, int> { { "a", 1 }, { "b", 2 } };
            observable.OnBeforeSerialize();
            observable.Clear();
            observable.OnAfterDeserialize();
            Assert.AreEqual(2, observable.Count);
            Assert.AreEqual(2, observable["b"]);

            UniDictionary<string, int> plain = new UniDictionary<string, int> { { "k", 7 } };
            plain.OnBeforeSerialize();
            plain.Clear();
            plain.OnAfterDeserialize();
            Assert.AreEqual(7, plain["k"]);
        }

        [Test]
        public void ObservableEvents_Fire()
        {
            UniObservableQueue<int> queue = new UniObservableQueue<int>();
            List<string> log = new List<string>();
            queue.ItemAdded += v => log.Add("+" + v);
            queue.ItemRemoved += v => log.Add("-" + v);
            queue.CollectionChanged += (sender, args) => log.Add(args.Action.ToString());

            queue.Enqueue(5);
            queue.Dequeue();
            queue.Enqueue(6);
            queue.Clear();

            CollectionAssert.AreEqual(new[] { "+5", "Add", "-5", "Remove", "+6", "Add", "Reset" }, log);
        }

        [Test]
        public void SerializedFieldName_IsUnchanged()
        {
            FieldInfo field = typeof(UniObservableCollectionBase<int>).GetField("_serialized", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field);
            Assert.IsTrue(field.IsDefined(typeof(SerializeField), false));
            Assert.IsTrue(typeof(IUniObservableList<int>).IsAssignableFrom(typeof(UniObservableList<int>)));
        }

        #endregion
    }
}
