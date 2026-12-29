using System;
using System.Collections.Generic;
using UnityEngine;
#if COCOALIB_UNITASK
using System.Threading;

using Cysharp.Threading.Tasks;
#endif

using Cocoa.Lib.Common;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.SpriteAnimation
{
    //== 핸들 콜백 등록, 종료 결과 알림, 콜백 호출 안전장치.
    public sealed partial class SpriteAnimationState
    {
        #region IAnimationHandleSource

        //== 공통 핸들(AnimationHandle)이 부르는 쪽입니다.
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
            if (callback != null && TryGetPending(id, out Entry entry))
            {
                entry.AnyEvents.Add(new AnyEventCallback(callback));
            }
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

        #region Internal API - Handle

        internal bool IsActiveEntry(long id)
        {
            return _entryById.TryGetValue(id, out Entry entry) && !entry.IsResolved;
        }

        internal void AddStart(long id, Action callback)
        {
            if (callback != null && TryGetPending(id, out Entry entry) && !entry.IsStarted)
            {
                entry.Starts.Add(callback);
            }
        }

        internal void AddEnd(long id, Action<AnimationEndReason> callback)
        {
            if (_entryById.TryGetValue(id, out Entry entry))
            {
                entry.Callbacks.AddEnd(callback, _invoker);
            }
        }

        internal void AddComplete(long id, Action callback)
        {
            if (_entryById.TryGetValue(id, out Entry entry))
            {
                entry.Callbacks.AddComplete(callback, _invoker);
            }
        }

        internal void AddInterrupt(long id, Action callback)
        {
            if (_entryById.TryGetValue(id, out Entry entry))
            {
                entry.Callbacks.AddInterrupt(callback, _invoker);
            }
        }

        internal void AddLoop(long id, Action callback)
        {
            if (callback != null && TryGetPending(id, out Entry entry))
            {
                entry.Loops.Add(callback);
            }
        }

        internal void AddEvent(long id, string eventName, Action<SpriteEvent> callback)
        {
            if (callback != null && TryGetSubscribers(id, eventName, out List<EventCallback> subscribers))
            {
                subscribers.Add(new EventCallback(callback));
            }
        }

        internal void AddEvent(long id, string eventName, Action callback)
        {
            if (callback != null && TryGetSubscribers(id, eventName, out List<EventCallback> subscribers))
            {
                subscribers.Add(new EventCallback(callback));
            }
        }

        //== 이벤트 이름의 구독자 목록. 기록과 함께 풀에서 재사용되므로 같은 이름은 처음 한 번만 만듭니다.
        private bool TryGetSubscribers(long id, string eventName, out List<EventCallback> subscribers)
        {
            subscribers = null;
            if (string.IsNullOrEmpty(eventName) || !TryGetPending(id, out Entry entry))
            {
                return false;
            }

            WarnIfUnknownEvent(entry, eventName);
            if (!entry.EventCallbacks.TryGetValue(eventName, out subscribers))
            {
                subscribers = new List<EventCallback>();
                entry.EventCallbacks.Add(eventName, subscribers);
            }

            return true;
        }

        internal void AddAnyEvent(long id, Action<SpriteEvent> callback)
        {
            if (callback != null && TryGetPending(id, out Entry entry))
            {
                entry.AnyEvents.Add(new AnyEventCallback(callback));
            }
        }

        internal void Cancel(long id)
        {
            if (_entryById.TryGetValue(id, out Entry entry))
            {
                Resolve(entry, AnimationEndReason.Canceled);
            }
        }

#if COCOALIB_UNITASK
        internal UniTask<AnimationEndReason> WaitAsync(long id, CancellationToken cancellationToken)
        {
            return _entryById.TryGetValue(id, out Entry entry)
                ? entry.Callbacks.WaitAsync(cancellationToken)
                : UniTask.FromResult(AnimationEndReason.Canceled);
        }
#endif

        #endregion

        #region Private Helpers - Resolve

        private void Resolve(Entry entry, AnimationEndReason result)
        {
            if (entry.IsResolved)
            {
                return;
            }

            //== 완료나 중단이어도 주인이 사라졌으면 OwnerInactive 로 바꿔, 재사용된 오브젝트에 콜백이 가지 않게 합니다.
            if ((result == AnimationEndReason.Completed || result == AnimationEndReason.Interrupted) && !IsEntryAlive(entry))
            {
                result = AnimationEndReason.OwnerInactive;
            }

            entry.Callbacks.Resolve(result);
            if (!entry.IsOnTrack)
            {
                _hasReleasable = true;
            }

            //== 기록은 콜백을 부르는 동안 풀로 돌아가지 않으므로(_callbackDepth) 목록을 그대로 돌며 부르고 끝나면 비웁니다.
            //== 나머지 콜백 목록도 기다리는 쪽을 깨우기 전에 비웁니다(깨운 뒤에는 이 기록이 다른 재생에 재사용될 수 있음).
            entry.Callbacks.Notify(_invoker, entry.ClearOtherCallbacks);
        }

        private bool IsEntryAlive(Entry entry)
        {
            return InvokeAlive(entry.IsAlive ?? IsOwnerAlive);
        }

        private bool InvokeAlive(Func<bool> alive)
        {
            if (alive == null)
            {
                return true;
            }

            //== 술어 안에서 Play 해도 처리 중인 기록이 재사용되지 않게 콜백과 같이 다룹니다.
            _callbackDepth++;
            try
            {
                return alive();
            }
            catch (Exception exception)
            {
                Log.Error($"[SpriteAnimation] owner 술어에서 예외 발생: {exception}");
                return false;
            }
            finally
            {
                _callbackDepth--;
            }
        }

        private void EndAll(AnimationEndReason result)
        {
            for (int i = 0; i < _tracks.Count; i++)
            {
                DetachAll(_tracks[i], _scratch);
                _tracks[i].Wait = 0d;
                SetFrame(_tracks[i], -1);
            }

            ResolveScratch(result);
        }

        //== 트랙의 지금 재생과 큐를 떼어 list 에 모읍니다. 콜백은 아직 부르지 않습니다.
        private void DetachAll(Track track, List<Entry> list)
        {
            if (track.Current != null)
            {
                MarkOffTrack(track.Current);
                list.Add(track.Current);
                track.Current = null;
            }

            for (int i = 0; i < track.Queue.Count; i++)
            {
                MarkOffTrack(track.Queue[i]);
                list.Add(track.Queue[i]);
            }

            track.Queue.Clear();
        }

        //== 트랙에서 뗀 기록이 이미 끝났다면 풀로 돌릴 수 있다고 표시합니다. 아직 끝나지 않았다면 Resolve 에서 표시합니다.
        private void MarkOffTrack(Entry entry)
        {
            entry.IsOnTrack = false;
            if (entry.IsResolved)
            {
                _hasReleasable = true;
            }
        }

        private void ResolveScratch(AnimationEndReason result)
        {
            if (_scratch.Count == 0)
            {
                return;
            }

            //== 콜백 안에서 다시 _scratch 를 쓸 수 있으므로 풀에서 빌린 리스트로 옮겨 처리합니다.
            List<Entry> entries = _listPool.Count > 0 ? _listPool.Pop() : new List<Entry>();
            for (int i = 0; i < _scratch.Count; i++)
            {
                entries.Add(_scratch[i]);
            }

            _scratch.Clear();
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    Resolve(entries[i], result);
                }
            }
            finally
            {
                entries.Clear();
                _listPool.Push(entries);
            }
        }

        #endregion

        #region Private Helpers - Safety

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void WarnIfUnknownEvent(Entry entry, string eventName)
        {
            if (_sheet != null && !_sheet.HasEvent(entry.ClipName, eventName))
            {
                Log.Warning($"[SpriteAnimation] 애니메이션 '{entry.ClipName}' 에 이벤트 '{eventName}' 이 없습니다. 콜백이 호출되지 않습니다.");
            }
        }

        //== 구독자를 차례로 부르되, 앞 구독자가 재생을 끝내거나 취소하면 남은 구독자는 부르지 않습니다. 할당하지 않습니다.
        private void InvokeWhilePending(Entry entry, long id, List<Action> list)
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                _callbackDepth++;
                try
                {
                    list[i]();
                }
                catch (Exception exception)
                {
                    Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}");
                }
                finally
                {
                    _callbackDepth--;
                }
            }
        }

        private void InvokeWhilePending<TCallback, T>(Entry entry, long id, List<TCallback> list, T value)
            where TCallback : struct, ICallback<T>
        {
            int count = list.Count;
            for (int i = 0; i < count && i < list.Count && IsPending(entry, id); i++)
            {
                _callbackDepth++;
                try
                {
                    list[i].Invoke(value);
                }
                catch (Exception exception)
                {
                    Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}");
                }
                finally
                {
                    _callbackDepth--;
                }
            }
        }

        private void InvokeOnce(Action callback)
        {
            _callbackDepth++;
            try
            {
                callback();
            }
            catch (Exception exception)
            {
                Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}");
            }
            finally
            {
                _callbackDepth--;
            }
        }

        private void InvokeOnce<T>(Action<T> callback, T value)
        {
            _callbackDepth++;
            try
            {
                callback(value);
            }
            catch (Exception exception)
            {
                Log.Error($"[SpriteAnimation] 콜백에서 예외 발생: {exception}");
            }
            finally
            {
                _callbackDepth--;
            }
        }

        #endregion
    }
}
