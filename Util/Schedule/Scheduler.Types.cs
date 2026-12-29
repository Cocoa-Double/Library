using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Util
{
    public partial class Scheduler
    {
        #region Nested Types

        /// <summary>Tick 콜백에 전달되는 진행 정보입니다.</summary>
        public readonly struct TickInfo
        {
            /// <summary>이번이 몇 번째 호출인지. 0부터 시작합니다.</summary>
            public readonly int IterationIndex;

            /// <summary>남은 호출 횟수. 무한 반복은 -1 입니다.</summary>
            public readonly int RemainingCount;

            /// <summary>마지막 호출인지 여부. 무한 반복은 항상 false 입니다.</summary>
            public readonly bool IsLastIteration;

            /// <summary>스케줄 ID.</summary>
            public readonly long ScheduleId;

            internal TickInfo(int iterationIndex, int remainingCount, bool isLastIteration, long scheduleId)
            {
                IterationIndex = iterationIndex;
                RemainingCount = remainingCount;
                IsLastIteration = isLastIteration;
                ScheduleId = scheduleId;
            }
        }

        //== 등록된 스케줄 한 건. 풀에서 재사용하므로 Reset 이 모든 필드를 빠짐없이 덮어써야 합니다.
        //== 콜백 호출과 풀 반납은 가상 메서드로 두어, 상태를 함께 넘기는 StateSchedule 이 박싱 없이 끼어들 수 있게 합니다.
        private class Schedule
        {
            public const int InfiniteLoop = -1;

            public long Id;
            public Action<TickInfo> TickHandler;
            public Action CompletedHandler;
            public float Interval;
            public int LoopCount;
            public bool IsRealTime;

            public float ElapsedTime;
            public int IterationIndex;
            public bool IsCanceled;
            public bool IsPaused;

            //== fireImmediately 로 등록된 경우 첫 Update 에서 한 번 즉시 발화시키기 위한 플래그입니다.
            public bool PendingImmediateFire;

            //== RegisterXxxFor 로 등록된 경우에만 true. Owner 가 파괴되면 스케줄도 정리합니다.
            public bool TrackOwner;
            public MonoBehaviour Owner;

            public bool IsInfinite
            {
                get { return LoopCount == InfiniteLoop; }
            }

            //== 콜백은 호출부에서 따로 채웁니다. 여기서는 콜백을 비워 이전 등록의 것이 남지 않게만 합니다.
            public void Reset(
                long id,
                float interval,
                int loopCount,
                bool isRealTime,
                bool fireImmediately,
                MonoBehaviour owner,
                bool trackOwner)
            {
                Id = id;
                TickHandler = null;
                CompletedHandler = null;
                Interval = interval;
                LoopCount = loopCount;
                IsRealTime = isRealTime;

                ElapsedTime = 0f;
                IterationIndex = 0;
                IsCanceled = false;
                IsPaused = false;
                PendingImmediateFire = fireImmediately;

                Owner = owner;
                TrackOwner = trackOwner;
            }

            public virtual void InvokeTickHandler(TickInfo info)
            {
                TickHandler?.Invoke(info);
            }

            public virtual void InvokeCompletedHandler()
            {
                CompletedHandler?.Invoke();
            }

            //== 풀에 넣기 전에 외부 참조를 끊습니다. 그대로 두면 재사용될 때까지 콜백과 owner 가 살아남습니다.
            public virtual void ReleaseReferences()
            {
                TickHandler = null;
                CompletedHandler = null;
                Owner = null;
            }

            public virtual void ReturnToPool(Scheduler scheduler)
            {
                scheduler._schedulePool.Enqueue(this);
            }
        }

        //== 상태를 함께 넘기는 스케줄. 상태를 제네릭 필드로 들고 있어 값 타입도 박싱하지 않고, 람다 캡처 없이 콜백을 걸 수 있습니다.
        //== 상태 타입마다 풀을 따로 둡니다. 스케줄러는 메인 스레드 전용이므로 여러 스케줄러가 풀을 공유해도 됩니다.
        private sealed class StateSchedule<TState> : Schedule
        {
            private static readonly Stack<StateSchedule<TState>> Pool = new Stack<StateSchedule<TState>>();

            public TState State;
            public Action<TickInfo, TState> StateTickHandler;
            public Action<TState> StateCompletedHandler;

            public static StateSchedule<TState> Rent()
            {
                if (Pool.Count > 0)
                {
                    return Pool.Pop();
                }

                return new StateSchedule<TState>();
            }

            public override void InvokeTickHandler(TickInfo info)
            {
                StateTickHandler?.Invoke(info, State);
            }

            public override void InvokeCompletedHandler()
            {
                StateCompletedHandler?.Invoke(State);
            }

            public override void ReleaseReferences()
            {
                base.ReleaseReferences();
                State = default;
                StateTickHandler = null;
                StateCompletedHandler = null;
            }

            public override void ReturnToPool(Scheduler scheduler)
            {
                Pool.Push(this);
            }
        }

        #endregion
    }
}
