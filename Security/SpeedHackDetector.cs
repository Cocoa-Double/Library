using System;
using UnityEngine;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 게임 속도를 빠르게 만드는 치트를 감지합니다. 두 가지를 봅니다.
    /// </summary>
    /// <remarks>
    /// 1. Time.timeScale 감시: 치트 도구가 Unity 게임의 배속 값을 직접 올리는 경우입니다. 주기 검사마다 MaxTimeScale 을 넘는지 봅니다.
    /// <para>
    /// 2. 서버 시각 대비 시계 비율: 치트 도구가 운영체제의 시간 함수를 가로채 게임 안의 시계 전체를 빠르게 만드는 경우입니다. timeScale 은 그대로라 1번으로는 못 잡습니다.
    /// 서버 응답을 받을 때마다 SubmitTrustedTime 으로 서버 시각을 넘기면, 서버 시각이 흐른 만큼 게임 시계(Time.realtimeSinceStartupAsDouble)가 얼마나 흘렀는지 비교합니다.
    /// 서버 시각에는 네트워크 지연이 섞이므로 MinCompareWindow 이상 떨어진 두 시각만 비교하고, 비교한 뒤에는 기준을 지금으로 옮겨 다음 구간을 새로 잽니다.
    /// 구간마다 따로 재므로 잠깐만 켰다 끄는 속도 조작도 그 구간 안에서 잡힙니다.
    /// </para>
    /// <para>
    /// 캐시되었거나 재전송된 오래된 응답의 시각을 넘기면 서버 시각이 덜 흐른 것처럼 보여 오탐이 날 수 있습니다. 새로 받은 응답의 시각만 넘기세요.
    /// 서버 시각이 거꾸로 가면(서버 교체, 잘못된 응답) 기준을 다시 잡습니다. 앱이 백그라운드에 있던 동안 게임 시계가 덜 흐를 수는 있어도 더 흐르지는 않으므로 오탐으로 이어지지 않습니다.
    /// 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    public sealed class SpeedHackDetector : CheatDetectorBase
    {
        #region Constants

        //== timeScale 은 float 라 정확히 같은 값으로 돌아오지 않을 수 있어 여유를 둡니다.
        private const float TimeScaleTolerance = 0.01f;

        private static readonly TimeSpan MinWindowFloor = TimeSpan.FromMinutes(1);

        #endregion

        #region Fields

        private TimeSpan _minCompareWindow = TimeSpan.FromMinutes(10);
        private bool _hasBase;
        private DateTime _baseTrustedUtc;
        private double _baseRealtime;

        #endregion

        #region Properties

        /// <summary>게임이 정상적으로 쓰는 가장 큰 timeScale. 기본값 1. 배속 기능이 있는 게임은 그 최대 배속으로 올리고, 감시를 끄려면 float.PositiveInfinity 를 넣으세요.</summary>
        public float MaxTimeScale { get; set; } = 1f;

        /// <summary>서버 시각 1초에 게임 시계가 이보다 많이 흐르면 속도 조작으로 봅니다. 기본값 1.5.</summary>
        public double MaxClockRatio { get; set; } = 1.5d;

        /// <summary>시계 비율을 비교할 최소 구간. 짧으면 네트워크 지연과 초 단위 반올림이 오차가 됩니다. 기본값 10분, 1분보다 짧게는 둘 수 없습니다.</summary>
        public TimeSpan MinCompareWindow
        {
            get { return _minCompareWindow; }
            set { _minCompareWindow = value < MinWindowFloor ? MinWindowFloor : value; }
        }

        #endregion

        #region Constructors

        /// <param name="checkIntervalSeconds">timeScale 을 검사할 간격(초). 0 이하면 timeScale 감시를 하지 않고 서버 시각 비교만 합니다.</param>
        public SpeedHackDetector(float checkIntervalSeconds = 1f)
            : base("SpeedHack", checkIntervalSeconds)
        {
        }

        #endregion

        #region Public API

        /// <summary>서버에서 받은 시각을 넘깁니다. 서버 응답을 받을 때마다 부르세요. 감지기가 멈춰 있으면 무시합니다.</summary>
        /// <param name="trustedUtc">서버 시각. 기기 시계로 만든 값이나 ServerTimeAnchor 로 추정한 값을 넘기면 비교가 되지 않습니다.</param>
        public void SubmitTrustedTime(DateTime trustedUtc)
        {
            if (!IsRunning)
            {
                return;
            }

            trustedUtc = ServerTimeAnchor.ToUtc(trustedUtc);
            double realtime = Time.realtimeSinceStartupAsDouble;
            if (!_hasBase)
            {
                SetBase(trustedUtc, realtime);
                return;
            }

            double trustedElapsed = (trustedUtc - _baseTrustedUtc).TotalSeconds;
            if (trustedElapsed < 0d)
            {
                SetBase(trustedUtc, realtime);
                return;
            }

            if (trustedElapsed <= 0d || trustedElapsed < _minCompareWindow.TotalSeconds)
            {
                return;
            }

            double localElapsed = realtime - _baseRealtime;
            double ratio = localElapsed / trustedElapsed;
            SetBase(trustedUtc, realtime);

            if (ratio > MaxClockRatio)
            {
                Raise(ratio, $"서버 시각 {trustedElapsed:F0}초 동안 게임 시계 {localElapsed:F0}초 흐름 ({ratio:F2}배)");
            }
        }

        /// <summary>서버가 유닉스 시각(초)으로 알려 줄 때 씁니다.</summary>
        public void SubmitTrustedTime(long unixSeconds)
        {
            SubmitTrustedTime(DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime);
        }

        #endregion

        #region Protected API

        protected override void OnStarted()
        {
            //== 멈춰 있던 동안의 시간이 다음 비교에 섞이지 않게 기준을 지웁니다.
            _hasBase = false;
        }

        protected override void Check()
        {
            float timeScale = Time.timeScale;
            if (timeScale > MaxTimeScale + TimeScaleTolerance)
            {
                Raise(timeScale, $"timeScale {timeScale:F2} 가 최대 {MaxTimeScale:F2} 를 넘음");
            }
        }

        #endregion

        #region Private Helpers

        private void SetBase(DateTime trustedUtc, double realtime)
        {
            _hasBase = true;
            _baseTrustedUtc = trustedUtc;
            _baseRealtime = realtime;
        }

        #endregion
    }
}
