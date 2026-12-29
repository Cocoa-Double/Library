using System;
using System.Collections.Generic;
using NUnit.Framework;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>SafeEvent 가 구독자마다 예외를 따로 잡아 나머지를 계속 부르는지, 로그 형식이 맞는지 확인합니다.</summary>
    public sealed class SafeEventTests
    {
        #region Fields

        private readonly List<string> _errors = new List<string>();

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _errors.Clear();
            SafeEvent.ErrorSink = _errors.Add;
        }

        [TearDown]
        public void TearDown()
        {
            SafeEvent.ErrorSink = null;
        }

        #endregion

        #region Tests

        [Test]
        public void Raise_ContinuesAfterThrowingSubscriber()
        {
            List<int> calls = new List<int>();
            Action handlers = () => calls.Add(1);
            handlers += () => throw new InvalidOperationException("boom");
            handlers += () => calls.Add(3);

            SafeEvent.Raise(handlers, "[Test]", "Changed");

            CollectionAssert.AreEqual(new[] { 1, 3 }, calls);
            Assert.AreEqual(1, _errors.Count);
            StringAssert.StartsWith("[Test] Changed 구독자에서 예외 발생: ", _errors[0]);
            StringAssert.Contains("boom", _errors[0]);
        }

        [Test]
        public void RaiseGeneric_PassesArgumentsToEverySubscriber()
        {
            List<string> calls = new List<string>();
            Action<string, int> handlers = (a, b) => throw new Exception("first");
            handlers += (a, b) => calls.Add(a + b);

            SafeEvent.Raise(handlers, "x", 7, "[Test]", "Pair");
            Action<int> single = v => calls.Add("v" + v);
            SafeEvent.Raise(single, 5, "[Test]", "Single");
            Action<int, int, int> triple = (a, b, c) => calls.Add((a + b + c).ToString());
            triple += (a, b, c) => throw new Exception("third");
            SafeEvent.Raise(triple, 1, 2, 3, "[Test]", "Triple");

            CollectionAssert.AreEqual(new[] { "x7", "v5", "6" }, calls);
            Assert.AreEqual(2, _errors.Count);
        }

        [Test]
        public void Raise_NullHandlers_DoesNothing()
        {
            SafeEvent.Raise((Action)null, "[Test]", "None");
            SafeEvent.Raise((Action<int>)null, 1, "[Test]", "None");
            SafeEvent.Raise((Delegate[])null, 1, "[Test]", "None");
            Assert.AreEqual(0, _errors.Count);
        }

        [Test]
        public void CachedList_ReusesArrayUntilCleared()
        {
            int sum = 0;
            Action<int> handlers = v => sum += v;
            handlers += v => throw new Exception("x");
            handlers += v => sum += v * 10;
            Delegate[] cache = null;

            Delegate[] first = SafeEvent.GetCachedInvocationList(handlers, ref cache);
            Delegate[] second = SafeEvent.GetCachedInvocationList(handlers, ref cache);
            SafeEvent.Raise(first, 2, "[Test]", "Cached");

            Assert.AreSame(first, second);
            Assert.AreEqual(22, sum);
            Assert.AreEqual(1, _errors.Count);
            Assert.IsNull(SafeEvent.GetCachedInvocationList(null, ref cache));
        }

        [Test]
        public void Invoke_SingleCallback_LogsWithWhat()
        {
            SafeEvent.Invoke(() => throw new Exception("a"), "[Test]");
            SafeEvent.Invoke<int>(v => throw new Exception("b"), 1, "[Test]", "'key'");
            int received = 0;
            SafeEvent.Invoke<int, int>((a, b) => received = a + b, 2, 3, "[Test]");

            Assert.AreEqual(5, received);
            Assert.AreEqual(2, _errors.Count);
            StringAssert.StartsWith("[Test] 콜백에서 예외 발생: ", _errors[0]);
            StringAssert.StartsWith("[Test] 'key' 콜백에서 예외 발생: ", _errors[1]);
        }

        #endregion
    }
}
