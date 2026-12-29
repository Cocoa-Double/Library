using System;
using System.Collections.Generic;
using NUnit.Framework;

using Cocoa.Lib.Common;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 스프라이트·Spine 재생기가 함께 쓰는 종료 콜백 묶음(PlaybackCallbacks)의 순서와 규칙을 확인합니다.
    /// </summary>
    public sealed class SpritePlaybackCallbacksTests
    {
        #region Nested Types

        private sealed class RecordingInvoker : IPlaybackCallbackInvoker
        {
            public int Count;

            public void Invoke(Action callback)
            {
                Count++;
                try
                {
                    callback();
                }
                catch (InvalidOperationException)
                {
                }
            }

            public void Invoke(Action<AnimationEndReason> callback, AnimationEndReason reason)
            {
                Count++;
                try
                {
                    callback(reason);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        #endregion

        #region Tests

        [Test]
        public void Notify_CallsResultSpecificThenEnds_ThenBeforeWake()
        {
            PlaybackCallbacks callbacks = new PlaybackCallbacks();
            RecordingInvoker invoker = new RecordingInvoker();
            List<string> log = new List<string>();
            callbacks.AddEnd(reason => log.Add("end:" + reason), invoker);
            callbacks.AddComplete(() => log.Add("complete"), invoker);
            callbacks.AddInterrupt(() => log.Add("interrupt"), invoker);
            callbacks.AddEnd(reason => throw new InvalidOperationException(), invoker);
            callbacks.AddEnd(reason => log.Add("end2"), invoker);

            Assert.IsTrue(callbacks.Resolve(AnimationEndReason.Interrupted));
            Assert.IsFalse(callbacks.Resolve(AnimationEndReason.Completed));
            callbacks.Notify(invoker, () => log.Add("wake"));

            CollectionAssert.AreEqual(new[] { "interrupt", "end:Interrupted", "end2", "wake" }, log);
            Assert.AreEqual(AnimationEndReason.Interrupted, callbacks.Result);
        }

        [Test]
        public void AddAfterResolve_InvokesImmediately_OnlyMatchingResult()
        {
            PlaybackCallbacks callbacks = new PlaybackCallbacks();
            RecordingInvoker invoker = new RecordingInvoker();
            callbacks.Resolve(AnimationEndReason.Completed);
            callbacks.Notify(invoker);

            List<string> log = new List<string>();
            callbacks.AddComplete(() => log.Add("complete"), invoker);
            callbacks.AddInterrupt(() => log.Add("interrupt"), invoker);
            callbacks.AddEnd(reason => log.Add("end:" + reason), invoker);
            callbacks.AddEnd(null, invoker);

            CollectionAssert.AreEqual(new[] { "complete", "end:Completed" }, log);
        }

        [Test]
        public void Notify_DoesNotCallCallbacksAddedDuringNotify_Twice()
        {
            PlaybackCallbacks callbacks = new PlaybackCallbacks();
            RecordingInvoker invoker = new RecordingInvoker();
            int late = 0;
            callbacks.AddEnd(reason => callbacks.AddEnd(_ => late++, invoker), invoker);
            callbacks.Resolve(AnimationEndReason.Canceled);
            callbacks.Notify(invoker);

            //== 끝난 뒤 건 콜백은 바로 한 번 불리고 목록에 남지 않습니다.
            Assert.AreEqual(1, late);
            callbacks.Notify(invoker);
            Assert.AreEqual(1, late);
        }

        [Test]
        public void Reset_ReturnsToPending()
        {
            PlaybackCallbacks callbacks = new PlaybackCallbacks();
            RecordingInvoker invoker = new RecordingInvoker();
            callbacks.Resolve(AnimationEndReason.OwnerInactive);
            callbacks.Reset();

            Assert.IsFalse(callbacks.IsResolved);
            Assert.AreEqual(AnimationEndReason.Completed, callbacks.Result);
            int ends = 0;
            callbacks.AddEnd(_ => ends++, invoker);
            Assert.AreEqual(0, ends);
        }

        #endregion
    }
}
