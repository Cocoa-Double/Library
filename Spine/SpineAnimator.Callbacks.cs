using System;
using System.Collections.Generic;
using UnityEngine;
using Spine.Unity;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;
using Cocoa.Lib.Util;

using SpineAnimation = Spine.Animation;
using SpineData = Spine.SkeletonData;
using SpineEvent = Spine.Event;
using SpineState = Spine.AnimationState;
using SpineTrackEntry = Spine.TrackEntry;

namespace Cocoa.Lib.Spine
{
    //== 핸들 콜백 등록과 콜백 호출 안전장치.
    public partial class SpineAnimator
    {
        #region IAnimationHandleSource

        bool IAnimationHandleSource.IsActive(long id)
        {
            return IsActiveEntry(id);
        }

        void IAnimationHandleSource.AddEnd(long id, Action<AnimationEndReason> callback)
        {
            AddEnd(id, callback);
        }

        void IAnimationHandleSource.AddComplete(long id, Action callback)
        {
            AddComplete(id, callback);
        }

        void IAnimationHandleSource.AddInterrupt(long id, Action callback)
        {
            AddInterrupt(id, callback);
        }

        void IAnimationHandleSource.AddEvent(long id, string eventName, Action callback)
        {
            AddEvent(id, eventName, callback);
        }

        void IAnimationHandleSource.AddAnyEvent(long id, Action<string> callback)
        {
            AddAnyEvent(id, callback);
        }

        void IAnimationHandleSource.Cancel(long id)
        {
            Cancel(id);
        }

#if COCOALIB_UNITASK
        UniTask<AnimationEndReason> IAnimationHandleSource.WaitAsync(long id, CancellationToken cancellationToken)
        {
            return WaitAsync(id, cancellationToken);
        }
#endif

        #endregion

        #region Internal API - SpineHandle

        internal bool IsActiveEntry(long id)
        {
            return _entries.TryGetValue(id, out PlayEntry entry) && !entry.IsResolved;
        }

        internal void AddEnd(long id, Action<AnimationEndReason> callback)
        {
            if (_entries.TryGetValue(id, out PlayEntry entry))
            {
                entry.Callbacks.AddEnd(callback, CallbackInvoker.Instance);
            }
        }

        internal void AddComplete(long id, Action callback)
        {
            if (_entries.TryGetValue(id, out PlayEntry entry))
            {
                entry.Callbacks.AddComplete(callback, CallbackInvoker.Instance);
            }
        }

        internal void AddInterrupt(long id, Action callback)
        {
            if (_entries.TryGetValue(id, out PlayEntry entry))
            {
                entry.Callbacks.AddInterrupt(callback, CallbackInvoker.Instance);
            }
        }

        internal void AddEvent(long id, string eventName, Action callback)
        {
            if (callback == null || string.IsNullOrEmpty(eventName) || !_entries.TryGetValue(id, out PlayEntry entry))
            {
                return;
            }

            //== 이벤트는 재생 중에만 발생하므로 끝난 재생에는 걸 의미가 없습니다.
            if (entry.IsResolved)
            {
                return;
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            //== 오타나 빠진 이벤트로 콜백이 영영 불리지 않는 일을 등록 시점에 알립니다. 타임라인을 훑으므로 개발 빌드에서만 확인합니다.
            var data = _target.SkeletonData;
            if (data != null && !SpineDiagnostics.HasEvent(data, entry.AnimationName, eventName))
            {
                List<string> available = SpineDiagnostics.GetEventNames(data, entry.AnimationName);
                string list = available.Count > 0 ? string.Join(", ", available) : "(없음)";
                Log.Warning($"[SpineAnimator] '{entry.AnimationName}' 에 '{eventName}' 이벤트가 없어 콜백이 호출되지 않습니다. 있는 이벤트: {list}");
            }
#endif

            if (entry.EventCallbacks == null)
            {
                entry.EventCallbacks = new Dictionary<string, List<Action>>(StringComparer.Ordinal);
            }

            if (!entry.EventCallbacks.TryGetValue(eventName, out List<Action> subscribers))
            {
                subscribers = new List<Action>();
                entry.EventCallbacks.Add(eventName, subscribers);
            }

            subscribers.Add(callback);
        }

        internal void AddAnyEvent(long id, Action<string> callback)
        {
            if (callback == null || !_entries.TryGetValue(id, out PlayEntry entry) || entry.IsResolved)
            {
                return;
            }

            entry.AnyEvents.Add(callback);
        }

        internal void Cancel(long id)
        {
            if (_entries.TryGetValue(id, out PlayEntry entry))
            {
                Resolve(entry, AnimationEndReason.Canceled);
            }
        }

#if COCOALIB_UNITASK
        //== 취소할 수 없는 토큰이면 취소를 붙이지 않습니다(기다릴 때마다 생기는 할당과 등록을 줄임).
        internal UniTask<AnimationEndReason> WaitAsync(long id, CancellationToken cancellationToken)
        {
            return _entries.TryGetValue(id, out PlayEntry entry)
                ? entry.Callbacks.WaitAsync(cancellationToken)
                : UniTask.FromResult(AnimationEndReason.Canceled);
        }
#endif

        #endregion

        #region Private Helpers - Invoke

        private static bool IsPending(PlayEntry entry, long id)
        {
            return entry.Id == id && !entry.IsResolved;
        }

        //== 구독자를 차례로 부르되, 앞 구독자가 재생을 끝내거나 취소하면 남은 구독자는 부르지 않습니다.
        //== 부르기 시작할 때의 개수만 부르므로 콜백 안에서 더한 구독자는 이번 이벤트에 섞이지 않습니다. 할당하지 않습니다.
        private static void InvokeWhilePending(PlayEntry entry, long id, List<Action> list)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                SafeInvoke(list[i]);
            }
        }

        private static void InvokeWhilePending<T>(PlayEntry entry, long id, List<Action<T>> list, T value)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                SafeInvoke(list[i], value);
            }
        }

        private static void SafeInvoke(Action callback)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback();
            }
            catch (Exception e)
            {
                Log.Error($"[SpineAnimator] 콜백에서 예외 발생: {e}");
            }
        }

        private static void SafeInvoke<T>(Action<T> callback, T arg)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(arg);
            }
            catch (Exception e)
            {
                Log.Error($"[SpineAnimator] 콜백에서 예외 발생: {e}");
            }
        }

        #endregion
    }
}
