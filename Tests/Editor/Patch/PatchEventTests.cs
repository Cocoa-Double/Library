using System;
using System.Collections.Generic;
using NUnit.Framework;

using Cocoa.Lib.Patch;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>킬 스위치·원격 설정 Changed 가 한 구독자의 예외로 뒤 구독자를 건너뛰지 않는지 확인합니다.</summary>
    public sealed class PatchEventTests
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
            PatchKillSwitch.ResetForTests();
            RemoteConfig.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            SafeEvent.ErrorSink = null;
            PatchKillSwitch.ResetForTests();
            RemoteConfig.ResetForTests();
        }

        #endregion

        #region Tests

        [Test]
        public void KillSwitchChanged_ThrowingSubscriber_DoesNotHideChangeFromLaterSubscribers()
        {
            bool seenDisabled = false;
            Action first = () => throw new InvalidOperationException("boom");
            Action second = () => seenDisabled = !PatchKillSwitch.IsDataPatchEnabled;
            PatchKillSwitch.Changed += first;
            PatchKillSwitch.Changed += second;
            try
            {
                PatchKillSwitch.ApplyVerified(new PatchKillSwitchData { disableDataPatch = true });
            }
            finally
            {
                PatchKillSwitch.Changed -= first;
                PatchKillSwitch.Changed -= second;
            }

            Assert.IsTrue(seenDisabled, "앞 구독자가 예외를 던져도 뒤 구독자가 꺼진 킬 스위치를 봐야 함");
            Assert.AreEqual(1, _errors.Count);
            StringAssert.StartsWith("[Patch] PatchKillSwitch.Changed 구독자에서 예외 발생: ", _errors[0]);
        }

        [Test]
        public void RemoteConfigChanged_ThrowingSubscriber_DoesNotStopLaterSubscribers()
        {
            int calls = 0;
            Action first = () => throw new InvalidOperationException("boom");
            Action second = () => calls++;
            RemoteConfig.Changed += first;
            RemoteConfig.Changed += second;
            try
            {
                RemoteConfig.RestoreSnapshot(new RemoteConfig.Snapshot { Layers = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal) });
            }
            finally
            {
                RemoteConfig.Changed -= first;
                RemoteConfig.Changed -= second;
            }

            Assert.AreEqual(1, calls);
            Assert.AreEqual(1, _errors.Count);
            StringAssert.StartsWith("[Patch] RemoteConfig.Changed 구독자에서 예외 발생: ", _errors[0]);
        }

        #endregion
    }
}
