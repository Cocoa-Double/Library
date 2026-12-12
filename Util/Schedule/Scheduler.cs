using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 시간 기반 콜백 스케줄러입니다. Unity 의 Update 사이클 위에서 동작합니다.
    /// RegisterInterval 은 일정 간격마다, RegisterOverDuration 은 지정한 총 시간 동안 균등하게,
    /// ScheduleOnce 는 지연 후 한 번만 콜백을 호출합니다.
    /// </summary>
    /// <remarks>
    /// 등록 인자가 잘못되면 예외를 던지지 않고 로그를 남긴 뒤 <see cref="ScheduleHandle.None"/> 을 반환합니다.
    /// 스케줄 등록은 대부분 게임 로직 도중에 일어나므로, 인자 하나 때문에 그 프레임 전체가 중단되지 않게 하기 위함입니다.
    /// </remarks>
    public class Scheduler : MonoBehaviour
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

        #region Constants

        //== 프레임이 크게 밀렸을 때 밀린 만큼을 한 프레임에 몰아 호출하면 그 프레임이 또 밀립니다.
        //== 정확한 호출 횟수보다 프레임 안정성을 택해 상한을 둡니다.
        private const int MaxTicksPerFrame = 64;

        #endregion

        #region Static

        private static Scheduler _defaultInstance;

        /// <summary>
        /// 라이브러리가 제공하는 공용 인스턴스. 첫 접근 시 DontDestroyOnLoad GameObject 를 만듭니다.
        /// 앱 종료 중에는 null 을 반환하므로 종료 시점에 접근하는 코드는 확인이 필요합니다.
        /// </summary>
        public static Scheduler Default
        {
            get
            {
                if (_defaultInstance != null)
                {
                    return _defaultInstance;
                }

                //== 종료 중에 만들면 정리되지 않은 GameObject 가 남습니다.
                if (AppLifecycle.IsQuitting)
                {
                    return null;
                }

                GameObject host = new GameObject("[Cocoa.Lib] Scheduler");
                DontDestroyOnLoad(host);
                _defaultInstance = host.AddComponent<Scheduler>();

                return _defaultInstance;
            }
        }

        #endregion

        #region Fields

        //== Update 순회용. 인덱스 순회가 필요해 리스트로 둡니다.
        private readonly List<Schedule> _schedules = new List<Schedule>();

        //== ID 조회용. 순회 리스트와 같은 인스턴스를 가리킵니다.
        private readonly Dictionary<long, Schedule> _scheduleById = new Dictionary<long, Schedule>();

        //== 해제된 항목 재사용 풀. 스케줄 등록이 잦은 구간에서 매번 새로 할당하지 않게 합니다.
        private readonly Queue<Schedule> _schedulePool = new Queue<Schedule>();

        //== 마지막으로 발급한 스케줄 ID. 0 은 빈 핸들용으로 예약되어 있어 첫 발급은 1 입니다.
        private long _lastScheduleId;

        //== 전역 일시정지 상태. 게이트에서 매번 확인하므로 이 값을 켜두면 새로 등록되는 스케줄도 정지 상태로 시작합니다.
        [SerializeField] private bool _allPaused;

        //== 인스펙터 확인용. ActiveCount 와 같은 값이며 값을 쓰지는 않습니다.
        [SerializeField, ReadOnly] private int _activeScheduleCount;

        #endregion

        #region Properties

        /// <summary>추적 중인 스케줄 수. 일시정지된 것도 포함합니다.</summary>
        public int ActiveCount
        {
            get { return _schedules.Count; }
        }

        /// <summary>전역 일시정지 상태인지 여부.</summary>
        public bool IsPausedAll
        {
            get { return _allPaused; }
        }

        #endregion

        #region Public API - RegisterInterval

        /// <summary>
        /// 일정 간격마다 콜백을 호출하는 스케줄을 등록합니다.
        /// </summary>
        /// <param name="delay">호출 간격(초). 0 이면 매 프레임 호출합니다.</param>
        /// <param name="count">총 호출 횟수. -1 이면 무한 반복입니다.</param>
        /// <param name="onTick">매 호출마다 실행할 콜백.</param>
        /// <param name="onCompleted">지정 횟수를 모두 채웠을 때 호출할 콜백. 무한 반복이나 취소 시에는 호출되지 않습니다.</param>
        /// <param name="isRealTime">true 면 unscaledDeltaTime 을 사용하고 PauseAll 에서 면제됩니다.</param>
        /// <param name="fireImmediately">true 면 첫 호출이 즉시 일어나고 그 다음부터 delay 간격으로 호출됩니다.</param>
        /// <remarks>
        /// delay 1.0, count 5 기준으로 fireImmediately 가 false 면 1.0 2.0 3.0 4.0 5.0 초에,
        /// true 면 0 1.0 2.0 3.0 4.0 초에 호출됩니다. 총 호출 횟수는 두 경우 모두 같습니다.
        /// </remarks>
        public ScheduleHandle RegisterInterval(
            float delay,
            int count,
            Action<TickInfo> onTick,
            Action onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            return RegisterIntervalInternal(null, false, delay, count, onTick, onCompleted, isRealTime, fireImmediately);
        }

        /// <summary>
        /// owner 의 수명에 묶인 Interval 스케줄입니다. owner 가 파괴되면 다음 Update 에서 취소됩니다.
        /// </summary>
        public ScheduleHandle RegisterIntervalFor(
            MonoBehaviour owner,
            float delay,
            int count,
            Action<TickInfo> onTick,
            Action onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            if (owner == null)
            {
                Log.Error("[Scheduler] RegisterIntervalFor: owner 가 null 입니다.", LogColor.Red);
                return ScheduleHandle.None;
            }

            return RegisterIntervalInternal(owner, true, delay, count, onTick, onCompleted, isRealTime, fireImmediately);
        }

        #endregion

        #region Public API - RegisterOverDuration

        /// <summary>
        /// 지정한 총 시간 동안 count 회를 균등한 간격으로 호출하는 스케줄을 등록합니다.
        /// </summary>
        /// <param name="duration">총 시간(초).</param>
        /// <param name="count">총 호출 횟수. 1 이상이어야 하며 무한 반복은 지원하지 않습니다.</param>
        /// <param name="onTick">매 호출마다 실행할 콜백.</param>
        /// <param name="onCompleted">지정 횟수를 모두 채웠을 때 호출할 콜백.</param>
        /// <param name="isRealTime">true 면 unscaledDeltaTime 을 사용하고 PauseAll 에서 면제됩니다.</param>
        /// <param name="fireImmediately">true 면 첫 호출이 0초에 일어납니다. count 가 2 이상이어야 합니다.</param>
        /// <remarks>
        /// duration 1.0, count 5 기준으로 fireImmediately 가 false 면 0.2 간격으로 0.2 부터 1.0 까지,
        /// true 면 0.25 간격으로 0 부터 1.0 까지 호출됩니다. 두 경우 모두 마지막 호출이 duration 시점에 일어납니다.
        /// </remarks>
        public ScheduleHandle RegisterOverDuration(
            float duration,
            int count,
            Action<TickInfo> onTick,
            Action onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            return RegisterOverDurationInternal(null, false, duration, count, onTick, onCompleted, isRealTime, fireImmediately);
        }

        /// <summary>
        /// owner 의 수명에 묶인 Duration 스케줄입니다. owner 가 파괴되면 다음 Update 에서 취소됩니다.
        /// </summary>
        public ScheduleHandle RegisterOverDurationFor(
            MonoBehaviour owner,
            float duration,
            int count,
            Action<TickInfo> onTick,
            Action onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            if (owner == null)
            {
                Log.Error("[Scheduler] RegisterOverDurationFor: owner 가 null 입니다.", LogColor.Red);
                return ScheduleHandle.None;
            }

            return RegisterOverDurationInternal(owner, true, duration, count, onTick, onCompleted, isRealTime, fireImmediately);
        }

        #endregion

        #region Public API - ScheduleOnce

        /// <summary>
        /// 지정한 지연 후 한 번만 콜백을 호출합니다. 호출 전이라면 Unregister 로 취소할 수 있습니다.
        /// </summary>
        /// <param name="delay">지연 시간(초).</param>
        /// <param name="onComplete">delay 후 호출할 콜백.</param>
        /// <param name="isRealTime">true 면 unscaledDeltaTime 을 사용하고 PauseAll 에서 면제됩니다.</param>
        public ScheduleHandle ScheduleOnce(float delay, Action onComplete, bool isRealTime = false)
        {
            return ScheduleOnceInternal(null, false, delay, onComplete, isRealTime);
        }

        /// <summary>
        /// owner 의 수명에 묶인 1회 스케줄입니다. owner 가 파괴되면 콜백 없이 취소됩니다.
        /// </summary>
        public ScheduleHandle ScheduleOnceFor(MonoBehaviour owner, float delay, Action onComplete, bool isRealTime = false)
        {
            if (owner == null)
            {
                Log.Error("[Scheduler] ScheduleOnceFor: owner 가 null 입니다.", LogColor.Red);
                return ScheduleHandle.None;
            }

            return ScheduleOnceInternal(owner, true, delay, onComplete, isRealTime);
        }

        #endregion

        #region Public API - State Overloads

        /// <summary>
        /// RegisterInterval 의 상태 전달 버전입니다. 기존 오버로드와 호출이 모호해지지 않도록 이름을 분리했습니다.
        /// 콜백이 state 를 인자로 받으므로 람다로 지역 변수를 캡처하지 않아도 되고, 값 타입 상태도 박싱하지 않습니다.
        /// </summary>
        /// <param name="state">콜백마다 그대로 넘길 상태.</param>
        /// <param name="onTick">매 호출마다 실행할 콜백. static 람다나 메서드 그룹을 쓰면 등록 시 할당이 없습니다.</param>
        /// <param name="onCompleted">지정 횟수를 모두 채웠을 때 호출할 콜백.</param>
        public ScheduleHandle RegisterIntervalWithState<TState>(
            float delay,
            int count,
            TState state,
            Action<TickInfo, TState> onTick,
            Action<TState> onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            return RegisterIntervalStateInternal(null, false, delay, count, state, onTick, onCompleted, isRealTime, fireImmediately);
        }

        /// <summary>owner 의 수명에 묶인, 상태를 함께 넘기는 Interval 스케줄입니다.</summary>
        public ScheduleHandle RegisterIntervalForWithState<TState>(
            MonoBehaviour owner,
            float delay,
            int count,
            TState state,
            Action<TickInfo, TState> onTick,
            Action<TState> onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            if (owner == null)
            {
                Log.Error("[Scheduler] RegisterIntervalForWithState: owner 가 null 입니다.", LogColor.Red);
                return ScheduleHandle.None;
            }

            return RegisterIntervalStateInternal(owner, true, delay, count, state, onTick, onCompleted, isRealTime, fireImmediately);
        }

        /// <summary>RegisterOverDuration 의 상태 전달 버전입니다.</summary>
        public ScheduleHandle RegisterOverDurationWithState<TState>(
            float duration,
            int count,
            TState state,
            Action<TickInfo, TState> onTick,
            Action<TState> onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            return RegisterOverDurationStateInternal(null, false, duration, count, state, onTick, onCompleted, isRealTime, fireImmediately);
        }

        /// <summary>owner 의 수명에 묶인, 상태를 함께 넘기는 Duration 스케줄입니다.</summary>
        public ScheduleHandle RegisterOverDurationForWithState<TState>(
            MonoBehaviour owner,
            float duration,
            int count,
            TState state,
            Action<TickInfo, TState> onTick,
            Action<TState> onCompleted = null,
            bool isRealTime = false,
            bool fireImmediately = false)
        {
            if (owner == null)
            {
                Log.Error("[Scheduler] RegisterOverDurationForWithState: owner 가 null 입니다.", LogColor.Red);
                return ScheduleHandle.None;
            }

            return RegisterOverDurationStateInternal(owner, true, duration, count, state, onTick, onCompleted, isRealTime, fireImmediately);
        }

        /// <summary>ScheduleOnce 의 상태 전달 버전입니다.</summary>
        /// <param name="state">콜백에 그대로 넘길 상태.</param>
        /// <param name="onComplete">delay 후 호출할 콜백.</param>
        public ScheduleHandle ScheduleOnceWithState<TState>(float delay, TState state, Action<TState> onComplete, bool isRealTime = false)
        {
            return ScheduleOnceStateInternal(null, false, delay, state, onComplete, isRealTime);
        }

        /// <summary>owner 의 수명에 묶인, 상태를 함께 넘기는 1회 스케줄입니다.</summary>
        public ScheduleHandle ScheduleOnceForWithState<TState>(MonoBehaviour owner, float delay, TState state, Action<TState> onComplete, bool isRealTime = false)
        {
            if (owner == null)
            {
                Log.Error("[Scheduler] ScheduleOnceForWithState: owner 가 null 입니다.", LogColor.Red);
                return ScheduleHandle.None;
            }

            return ScheduleOnceStateInternal(owner, true, delay, state, onComplete, isRealTime);
        }

        #endregion

        #region Public API - Pause

        /// <summary>지정한 스케줄을 일시정지합니다. realtime 스케줄도 이 호출로는 멈춥니다.</summary>
        public void Pause(long id)
        {
            if (_scheduleById.TryGetValue(id, out Schedule schedule))
            {
                schedule.IsPaused = true;
            }
        }

        /// <summary>
        /// 전역 일시정지 상태로 진입합니다. realtime 스케줄은 면제되어 계속 진행됩니다.
        /// 개별 플래그는 건드리지 않습니다. 게이트가 이 값을 직접 확인하므로 이후 등록되는 스케줄도 정지 상태로 시작합니다.
        /// </summary>
        public void PauseAll()
        {
            _allPaused = true;
        }

        #endregion

        #region Public API - Resume

        /// <summary>지정한 스케줄의 개별 일시정지를 해제합니다. 전역 일시정지 중이면 그대로 멈춰 있습니다.</summary>
        public void Resume(long id)
        {
            if (_scheduleById.TryGetValue(id, out Schedule schedule))
            {
                schedule.IsPaused = false;
            }
        }

        /// <summary>
        /// 전역 일시정지 상태를 해제합니다.
        /// 개별 Pause 로 멈춰둔 스케줄은 계속 멈춰 있습니다. 전역 정지가 개별 의도를 덮어쓰지 않게 하기 위함입니다.
        /// </summary>
        public void ResumeAll()
        {
            _allPaused = false;
        }

        #endregion

        #region Public API - Unregister

        /// <summary>
        /// 등록된 스케줄을 취소합니다. 실제 제거는 다음 Update 에서 일어나며 완료 콜백은 호출되지 않습니다.
        /// </summary>
        /// <returns>해당 ID 의 스케줄이 있어 취소되었는지 여부.</returns>
        public bool Unregister(long id)
        {
            if (!_scheduleById.TryGetValue(id, out Schedule schedule))
            {
                return false;
            }

            schedule.IsCanceled = true;
            return true;
        }

        /// <summary>등록된 모든 스케줄을 취소합니다.</summary>
        public void UnregisterAll()
        {
            for (int i = 0; i < _schedules.Count; i++)
            {
                _schedules[i].IsCanceled = true;
            }
        }

        #endregion

        #region Public API - Queries

        /// <summary>해당 ID 의 스케줄이 아직 살아있는지 여부. 취소 표시된 스케줄은 false 입니다.</summary>
        public bool IsActive(long id)
        {
            return _scheduleById.TryGetValue(id, out Schedule schedule) && !schedule.IsCanceled;
        }

        #endregion

        #region Unity Messages

        private void Update()
        {
            //== 프레임 안에서는 값이 바뀌지 않으므로 스케줄마다 엔진에 묻지 않고 한 번만 읽습니다.
            float deltaTime = Time.deltaTime;
            float unscaledDeltaTime = Time.unscaledDeltaTime;

            //== 프레임 시작 시점의 개수만 처리합니다. 콜백 안에서 새로 등록된 스케줄은 다음 프레임부터 진행합니다.
            int count = _schedules.Count;
            for (int i = 0; i < count; i++)
            {
                Schedule schedule = _schedules[i];

                if (schedule.IsCanceled)
                {
                    continue;
                }

                //== owner 가 사라진 스케줄은 완료 콜백 없이 정리합니다.
                if (schedule.TrackOwner && schedule.Owner == null)
                {
                    schedule.IsCanceled = true;
                    continue;
                }

                //== 일시정지 게이트. realtime 은 전역 정지에서 면제되지만 개별 Pause 는 그대로 적용됩니다.
                if (schedule.IsPaused || (_allPaused && !schedule.IsRealTime))
                {
                    continue;
                }

                if (schedule.PendingImmediateFire)
                {
                    schedule.PendingImmediateFire = false;
                    InvokeTick(schedule);

                    if (TryComplete(schedule))
                    {
                        continue;
                    }

                    //== 즉시 발화 콜백이 스스로를 취소하거나 정지시켰다면 같은 프레임에 한 번 더 발화하지 않습니다.
                    if (schedule.IsCanceled || schedule.IsPaused)
                    {
                        continue;
                    }
                }

                if (schedule.IsRealTime)
                {
                    schedule.ElapsedTime += unscaledDeltaTime;
                }
                else
                {
                    schedule.ElapsedTime += deltaTime;
                }

                AdvanceTicks(schedule);
            }

            RemoveCanceled();

            _activeScheduleCount = _schedules.Count;
        }

        private void OnDestroy()
        {
            //== 공용 인스턴스가 파괴되면 정적 참조를 끊어 다음 접근에서 새로 만들게 합니다.
            if (_defaultInstance == this)
            {
                _defaultInstance = null;
            }
        }

        #endregion

        #region Private Helpers - Registration

        private ScheduleHandle RegisterIntervalInternal(
            MonoBehaviour owner,
            bool trackOwner,
            float delay,
            int count,
            Action<TickInfo> onTick,
            Action onCompleted,
            bool isRealTime,
            bool fireImmediately)
        {
            if (!ValidateInterval(delay, count, onTick != null))
            {
                return ScheduleHandle.None;
            }

            Schedule schedule = RentSchedule();
            Activate(schedule, delay, count, isRealTime, fireImmediately, owner, trackOwner);
            schedule.TickHandler = onTick;
            schedule.CompletedHandler = onCompleted;

            return new ScheduleHandle(this, schedule.Id);
        }

        private ScheduleHandle RegisterIntervalStateInternal<TState>(
            MonoBehaviour owner,
            bool trackOwner,
            float delay,
            int count,
            TState state,
            Action<TickInfo, TState> onTick,
            Action<TState> onCompleted,
            bool isRealTime,
            bool fireImmediately)
        {
            if (!ValidateInterval(delay, count, onTick != null))
            {
                return ScheduleHandle.None;
            }

            StateSchedule<TState> schedule = StateSchedule<TState>.Rent();
            Activate(schedule, delay, count, isRealTime, fireImmediately, owner, trackOwner);
            schedule.State = state;
            schedule.StateTickHandler = onTick;
            schedule.StateCompletedHandler = onCompleted;

            return new ScheduleHandle(this, schedule.Id);
        }

        private ScheduleHandle RegisterOverDurationInternal(
            MonoBehaviour owner,
            bool trackOwner,
            float duration,
            int count,
            Action<TickInfo> onTick,
            Action onCompleted,
            bool isRealTime,
            bool fireImmediately)
        {
            if (!ValidateOverDuration(duration, count, fireImmediately, onTick != null, out float interval))
            {
                return ScheduleHandle.None;
            }

            Schedule schedule = RentSchedule();
            Activate(schedule, interval, count, isRealTime, fireImmediately, owner, trackOwner);
            schedule.TickHandler = onTick;
            schedule.CompletedHandler = onCompleted;

            return new ScheduleHandle(this, schedule.Id);
        }

        private ScheduleHandle RegisterOverDurationStateInternal<TState>(
            MonoBehaviour owner,
            bool trackOwner,
            float duration,
            int count,
            TState state,
            Action<TickInfo, TState> onTick,
            Action<TState> onCompleted,
            bool isRealTime,
            bool fireImmediately)
        {
            if (!ValidateOverDuration(duration, count, fireImmediately, onTick != null, out float interval))
            {
                return ScheduleHandle.None;
            }

            StateSchedule<TState> schedule = StateSchedule<TState>.Rent();
            Activate(schedule, interval, count, isRealTime, fireImmediately, owner, trackOwner);
            schedule.State = state;
            schedule.StateTickHandler = onTick;
            schedule.StateCompletedHandler = onCompleted;

            return new ScheduleHandle(this, schedule.Id);
        }

        private ScheduleHandle ScheduleOnceInternal(
            MonoBehaviour owner,
            bool trackOwner,
            float delay,
            Action onComplete,
            bool isRealTime)
        {
            if (!ValidateOnce(delay, onComplete != null))
            {
                return ScheduleHandle.None;
            }

            //== onComplete 를 tick 이 아니라 완료 콜백 자리에 그대로 넘깁니다.
            //== tick 으로 감싸면 호출마다 람다가 새로 할당되는데, 1회 호출에는 그럴 이유가 없습니다.
            Schedule schedule = RentSchedule();
            Activate(schedule, delay, 1, isRealTime, false, owner, trackOwner);
            schedule.CompletedHandler = onComplete;

            return new ScheduleHandle(this, schedule.Id);
        }

        private ScheduleHandle ScheduleOnceStateInternal<TState>(
            MonoBehaviour owner,
            bool trackOwner,
            float delay,
            TState state,
            Action<TState> onComplete,
            bool isRealTime)
        {
            if (!ValidateOnce(delay, onComplete != null))
            {
                return ScheduleHandle.None;
            }

            StateSchedule<TState> schedule = StateSchedule<TState>.Rent();
            Activate(schedule, delay, 1, isRealTime, false, owner, trackOwner);
            schedule.State = state;
            schedule.StateCompletedHandler = onComplete;

            return new ScheduleHandle(this, schedule.Id);
        }

        private static bool ValidateInterval(float delay, int count, bool hasTick)
        {
            if (delay < 0f)
            {
                Log.Error($"[Scheduler] RegisterInterval: delay 는 음수일 수 없습니다. (delay: {delay})", LogColor.Red);
                return false;
            }

            if (count == 0 || count < Schedule.InfiniteLoop)
            {
                Log.Error($"[Scheduler] RegisterInterval: count 는 1 이상이거나 무한 반복을 뜻하는 -1 이어야 합니다. (count: {count})", LogColor.Red);
                return false;
            }

            if (!hasTick)
            {
                Log.Error("[Scheduler] RegisterInterval: onTick 이 null 입니다.", LogColor.Red);
                return false;
            }

            return true;
        }

        private static bool ValidateOverDuration(float duration, int count, bool fireImmediately, bool hasTick, out float interval)
        {
            interval = 0f;

            if (duration <= 0f)
            {
                Log.Error($"[Scheduler] RegisterOverDuration: duration 은 0보다 커야 합니다. (duration: {duration})", LogColor.Red);
                return false;
            }

            if (count <= 0)
            {
                Log.Error($"[Scheduler] RegisterOverDuration: count 는 1 이상이어야 합니다. 무한 반복이 필요하면 RegisterInterval 을 쓰세요. (count: {count})", LogColor.Red);
                return false;
            }

            if (fireImmediately && count < 2)
            {
                Log.Error("[Scheduler] RegisterOverDuration: fireImmediately 는 count 가 2 이상일 때만 씁니다. 1회 즉시 호출은 ScheduleOnce 를 쓰세요.", LogColor.Red);
                return false;
            }

            if (!hasTick)
            {
                Log.Error("[Scheduler] RegisterOverDuration: onTick 이 null 입니다.", LogColor.Red);
                return false;
            }

            //== fireImmediately 면 첫 호출이 0초에 일어나므로 남은 구간을 count-1 로 나눕니다.
            //== 어느 쪽이든 마지막 호출이 정확히 duration 시점에 오도록 맞춘 계산입니다.
            if (fireImmediately)
            {
                interval = duration / (count - 1);
            }
            else
            {
                interval = duration / count;
            }

            return true;
        }

        private static bool ValidateOnce(float delay, bool hasComplete)
        {
            if (delay < 0f)
            {
                Log.Error($"[Scheduler] ScheduleOnce: delay 는 음수일 수 없습니다. (delay: {delay})", LogColor.Red);
                return false;
            }

            if (!hasComplete)
            {
                Log.Error("[Scheduler] ScheduleOnce: onComplete 가 null 입니다.", LogColor.Red);
                return false;
            }

            return true;
        }

        private Schedule RentSchedule()
        {
            if (_schedulePool.Count > 0)
            {
                return _schedulePool.Dequeue();
            }

            return new Schedule();
        }

        //== ID 를 발급하고 순회 목록과 ID 표에 올립니다. 콜백은 호출부가 바로 이어서 채웁니다.
        private void Activate(
            Schedule schedule,
            float interval,
            int loopCount,
            bool isRealTime,
            bool fireImmediately,
            MonoBehaviour owner,
            bool trackOwner)
        {
            long id = ++_lastScheduleId;
            schedule.Reset(id, interval, loopCount, isRealTime, fireImmediately, owner, trackOwner);

            _schedules.Add(schedule);
            _scheduleById[id] = schedule;
            _activeScheduleCount = _schedules.Count;
        }

        #endregion

        #region Private Helpers - Tick

        private void AdvanceTicks(Schedule schedule)
        {
            //== interval 이 0 이하면 매 프레임 1회 발화로 해석합니다.
            //== 그대로 아래 루프에 넣으면 경과 시간이 줄지 않아 빠져나오지 못하고 그 자리에서 멈춥니다.
            if (schedule.Interval <= 0f)
            {
                //== 이번 프레임 앞선 콜백에서 취소되거나 정지됐다면 발화하지 않습니다.
                if (schedule.IsCanceled || schedule.IsPaused)
                {
                    return;
                }

                InvokeTick(schedule);
                TryComplete(schedule);
                return;
            }

            int firedCount = 0;
            while (schedule.ElapsedTime >= schedule.Interval)
            {
                schedule.ElapsedTime -= schedule.Interval;
                InvokeTick(schedule);

                if (TryComplete(schedule))
                {
                    return;
                }

                //== 콜백이 스스로를 취소하거나 정지시켰다면 이번 프레임의 나머지 발화를 중단합니다.
                if (schedule.IsCanceled || schedule.IsPaused)
                {
                    return;
                }

                firedCount++;
                if (firedCount >= MaxTicksPerFrame)
                {
                    //== 남은 누적 시간을 버려 다음 프레임에 다시 몰리지 않게 합니다.
                    schedule.ElapsedTime = 0f;
                    return;
                }
            }
        }

        //== 지정 횟수를 다 채웠으면 완료 콜백을 호출하고 취소 표시를 남깁니다.
        private bool TryComplete(Schedule schedule)
        {
            if (schedule.IsInfinite || schedule.IterationIndex < schedule.LoopCount)
            {
                return false;
            }

            InvokeCompleted(schedule);
            schedule.IsCanceled = true;

            return true;
        }

        private void InvokeTick(Schedule schedule)
        {
            int remaining;
            bool isLast;

            if (schedule.IsInfinite)
            {
                remaining = Schedule.InfiniteLoop;
                isLast = false;
            }
            else
            {
                remaining = schedule.LoopCount - schedule.IterationIndex - 1;
                isLast = remaining == 0;
            }

            TickInfo info = new TickInfo(schedule.IterationIndex, remaining, isLast, schedule.Id);

            //== 콜백보다 먼저 올려둡니다. 콜백이 예외를 던져도 횟수는 소모되어 같은 회차를 무한히 반복하지 않습니다.
            schedule.IterationIndex++;

            try
            {
                schedule.InvokeTickHandler(info);
            }
            catch (Exception e)
            {
                //== 한 스케줄의 예외가 다른 스케줄을 멈추지 않도록 여기서 삼킵니다.
                Log.Error($"[Scheduler] tick 콜백에서 예외 발생 (id: {schedule.Id}): {e}", LogColor.Red);
            }
        }

        private void InvokeCompleted(Schedule schedule)
        {
            try
            {
                schedule.InvokeCompletedHandler();
            }
            catch (Exception e)
            {
                Log.Error($"[Scheduler] 완료 콜백에서 예외 발생 (id: {schedule.Id}): {e}", LogColor.Red);
            }
        }

        //== 취소된 항목을 한 번에 걷어냅니다. 이번 프레임에 새로 등록된 것까지 포함해 전체를 훑습니다.
        //== 중간 항목을 하나씩 RemoveAt 하면 지울 때마다 뒤쪽이 밀려 O(n·k) 가 되므로, 살아 있는 항목을 앞으로 당겨 모으고 끝을 한 번에 잘라냅니다.
        private void RemoveCanceled()
        {
            int total = _schedules.Count;
            int write = 0;

            for (int read = 0; read < total; read++)
            {
                Schedule schedule = _schedules[read];
                if (schedule.IsCanceled)
                {
                    Release(schedule);
                    continue;
                }

                if (write != read)
                {
                    _schedules[write] = schedule;
                }

                write++;
            }

            if (write < total)
            {
                _schedules.RemoveRange(write, total - write);
            }
        }

        private void Release(Schedule schedule)
        {
            _scheduleById.Remove(schedule.Id);

            //== 풀에 넣기 전에 외부 참조를 끊습니다. 그대로 두면 재사용될 때까지 콜백과 owner 가 살아남습니다.
            schedule.ReleaseReferences();
            schedule.ReturnToPool(this);
        }

        #endregion
    }
}
