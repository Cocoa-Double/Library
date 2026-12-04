using System;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 일정 간격으로 검사하는 감지기의 공통 뼈대입니다. 시작과 정지, 한 번만 알리는 감지, 구독자 예외 격리를 맡습니다.
    /// </summary>
    /// <remarks>
    /// 파생 클래스는 Check 에서 검사하고, 치트를 찾으면 Raise 를 부릅니다. Raise 는 검사를 멈추고 Detected 를 한 번만 발생시킵니다.
    /// 주기 검사는 Scheduler.Default 의 실시간 스케줄로 돌므로 Time.timeScale 과 Scheduler.PauseAll 의 영향을 받지 않습니다.
    /// 검사 간격을 0 이하로 주면 주기 검사 없이, 파생 클래스가 정한 다른 시점에만 검사합니다.
    /// </remarks>
    public abstract class CheatDetectorBase : ICheatDetector
    {
        #region Fields

        private readonly string _name;
        private readonly float _checkIntervalSeconds;
        private Action<CheatDetection> _detected;
        private ScheduleHandle _schedule;

        #endregion

        #region Properties

        public string Name
        {
            get { return _name; }
        }

        /// <summary>주기 검사 간격(초). 0 이하면 주기 검사를 하지 않습니다.</summary>
        public float CheckIntervalSeconds
        {
            get { return _checkIntervalSeconds; }
        }

        public bool IsRunning { get; private set; }

        public bool IsDetected { get; private set; }

        public CheatDetection LastDetection { get; private set; }

        #endregion

        #region Events

        public event Action<CheatDetection> Detected
        {
            add { _detected += value; }
            remove { _detected -= value; }
        }

        #endregion

        #region Constructors

        protected CheatDetectorBase(string name, float checkIntervalSeconds)
        {
            _name = string.IsNullOrEmpty(name) ? GetType().Name : name;
            _checkIntervalSeconds = checkIntervalSeconds;
        }

        #endregion

        #region Public API

        /// <remarks>이미 돌고 있는데 스케줄이 사라졌다면(UnregisterAll, 스케줄러 파괴) 다시 겁니다.</remarks>
        public void Start()
        {
            if (IsDetected)
            {
                return;
            }

            if (IsRunning)
            {
                EnsureScheduled();
                return;
            }

            IsRunning = true;
            OnStarted();

            //== OnStarted 안에서 감지해 이미 멈췄다면 스케줄을 걸지 않습니다.
            if (IsRunning)
            {
                EnsureScheduled();
            }
        }

        public void Stop()
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            _schedule.Unregister();
            _schedule = ScheduleHandle.None;
            OnStopped();
        }

        public void Reset()
        {
            Stop();
            IsDetected = false;
            LastDetection = default;
        }

        public void Trigger(string reason)
        {
            Raise(0d, $"manual: {reason}");
        }

        #endregion

        #region Protected API

        /// <summary>한 번 검사합니다. 주기 검사마다 불립니다.</summary>
        protected abstract void Check();

        /// <summary>Start 에서 스케줄을 걸기 직전에 불립니다. 이전 검사의 기준값을 지우거나 이벤트를 구독할 때 씁니다.</summary>
        protected virtual void OnStarted()
        {
        }

        /// <summary>Stop 에서 스케줄을 푼 뒤 불립니다. OnStarted 에서 구독한 이벤트를 풀 때 씁니다.</summary>
        protected virtual void OnStopped()
        {
        }

        /// <summary>치트를 알립니다. 이미 감지한 상태면 아무 일도 하지 않습니다. 검사를 멈춘 뒤 Detected 를 발생시킵니다.</summary>
        protected void Raise(double amount, string detail)
        {
            if (IsDetected)
            {
                return;
            }

            IsDetected = true;
            LastDetection = new CheatDetection(_name, amount, detail, DateTime.UtcNow);
            Stop();

            Log.Warning($"[{_name}] 치트 감지: {detail}", LogColor.Yellow);
            InvokeSafely(_detected, LastDetection, nameof(Detected));
        }

        /// <summary>구독자를 하나씩 불러, 한 구독자의 예외가 나머지 구독자와 검사 흐름을 막지 않게 합니다.</summary>
        protected void InvokeSafely<T>(Action<T> handlers, T arg, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<T>)list[i]).Invoke(arg);
                }
                catch (Exception e)
                {
                    Log.Error($"[{_name}] {eventName} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion

        #region Private Helpers

        private void EnsureScheduled()
        {
            if (_checkIntervalSeconds <= 0f || _schedule.IsValid)
            {
                return;
            }

            Scheduler scheduler = Scheduler.Default;
            if (scheduler == null)
            {
                //== 앱 종료 중에는 스케줄러가 없습니다.
                return;
            }

            _schedule = scheduler.RegisterInterval(_checkIntervalSeconds, -1, OnTick, isRealTime: true);
        }

        private void OnTick(Scheduler.TickInfo info)
        {
            if (!IsRunning)
            {
                return;
            }

            Check();
        }

        #endregion
    }
}
