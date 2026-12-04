using System;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 서버가 알려 준 시각을 기준점으로 잡고, 그 뒤로 흐른 시간을 더해 현재 시각을 추정합니다.
    /// </summary>
    /// <remarks>
    /// 흐른 시간은 Time.realtimeSinceStartupAsDouble 로 잽니다. 이 값은 부팅 이후 단조 증가하는 시계라, 사용자가 기기 날짜를 바꿔도 따라 움직이지 않습니다.
    /// 그래서 기준점을 한 번 잡은 뒤로는 기기 시계를 옮겨도 추정 시각은 그대로입니다.
    /// <para>
    /// 플랫폼에 따라 이 시계가 기기 절전 시간을 세지 않을 수 있습니다. 그러면 절전한 만큼 추정 시각이 뒤처지고, 시각 조작 감지가 정상 사용자를 잡을 수 있습니다.
    /// 그래서 세 가지로 막습니다. 기본값으로 앱이 백그라운드로 내려가거나 기기가 절전에 들어가면(<see cref="SystemPower"/>) 기준점을 버리고, 기준점이 MaxAge 보다 오래되면 쓰지 않습니다.
    /// 절전 신호는 Windows 에서만 받을 수 있고 Modern Standby 기기에서는 오지 않을 수 있어, 그런 경우 MaxAge 가 오차의 상한이 됩니다.
    /// 기준점을 버린 뒤에는 다음 SetServerTime 까지 TryGetUtcNow 가 false 입니다. 서버 시각을 받을 때마다 SetServerTime 을 불러 주세요.
    /// </para>
    /// <para>
    /// 속도 조작 도구는 이 시계도 빠르게 만들므로, 속도 조작 중에는 추정 시각이 앞서 갑니다. 속도 조작은 <see cref="SpeedHackDetector"/> 로 따로 잡으세요.
    /// 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    public sealed class ServerTimeAnchor : ITrustedTimeProvider, IDisposable
    {
        #region Constants

        //== 기기 시계의 자동 보정(NTP)처럼 작은 흔들림은 뒤로 옮긴 것으로 보지 않습니다.
        private const double DeviceClockToleranceSeconds = 60d;

        #endregion

        #region Fields

        private readonly bool _invalidateOnPause;
        private readonly bool _invalidateOnSystemSuspend;
        private int _anchorTransitionCount;
        private DateTime _anchorUtc;
        private double _anchorRealtime;
        private DateTime _anchorDeviceUtc;
        private bool _disposed;

        #endregion

        #region Properties

        /// <summary>기준점이 있어 현재 시각을 추정할 수 있는지.</summary>
        public bool HasTime { get; private set; }

        /// <summary>
        /// 기준점을 쓸 수 있는 최대 나이. 기본값 1시간. TimeCheatDetector 의 MoveThreshold(기본 65분)보다 짧게 두면, 절전 때문에 생기는 오차가 감지 임계값을 넘지 않습니다.
        /// 나이는 단조 시계와 기기 시계 중 더 많이 흐른 쪽으로 잽니다. 기기 시계를 앞으로 옮기면 기준점이 일찍 만료될 뿐, 감지는 다음 SetServerTime 뒤 검사에서 이어집니다.
        /// </summary>
        public TimeSpan MaxAge { get; set; } = TimeSpan.FromHours(1);

        #endregion

        #region Constructors

        /// <param name="invalidateOnPause">true 면 앱이 백그라운드로 내려갈 때 기준점을 버립니다.</param>
        /// <param name="invalidateOnSystemSuspend">true 면 기기가 절전에 들어갔다 깨어났을 때 기준점을 버립니다. 지원하지 않는 플랫폼에서는 아무 일도 하지 않습니다.</param>
        public ServerTimeAnchor(bool invalidateOnPause = true, bool invalidateOnSystemSuspend = true)
        {
            _invalidateOnPause = invalidateOnPause;
            _invalidateOnSystemSuspend = invalidateOnSystemSuspend;
            if (_invalidateOnPause)
            {
                AppLifecycle.PauseChanged += OnPauseChanged;
            }
        }

        #endregion

        #region Public API

        /// <summary>서버가 알려 준 시각으로 기준점을 다시 잡습니다. 서버 응답을 받을 때마다 부르면 됩니다.</summary>
        /// <param name="serverUtc">서버 시각. Kind 가 Local 이면 UTC 로 바꾸고, Unspecified 면 UTC 로 간주합니다.</param>
        public void SetServerTime(DateTime serverUtc)
        {
            _anchorUtc = ToUtc(serverUtc);
            _anchorRealtime = Time.realtimeSinceStartupAsDouble;
            _anchorDeviceUtc = DateTime.UtcNow;
            HasTime = true;

            if (_invalidateOnSystemSuspend)
            {
                //== 운영체제 등록은 GameObject 를 만들므로 생성자가 아닌 여기서, 메인 스레드일 때 시작합니다.
                SystemPower.EnsureStarted();
                _anchorTransitionCount = SystemPower.TransitionCount;
            }
        }

        /// <summary>서버가 유닉스 시각(초)으로 알려 줄 때 씁니다.</summary>
        public void SetServerTime(long unixSeconds)
        {
            SetServerTime(DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime);
        }

        /// <summary>기준점을 버립니다. 다음 SetServerTime 까지 TryGetUtcNow 는 false 입니다.</summary>
        public void Invalidate()
        {
            HasTime = false;
        }

        public bool TryGetUtcNow(out DateTime utcNow)
        {
            if (!HasTime)
            {
                utcNow = default;
                return false;
            }

            //== 절전 신호는 운영체제 스레드에서 바로 세므로, 깨어난 프레임에 이 검사가 먼저 돌아도 놓치지 않습니다.
            //== 진입과 복귀를 모두 세므로, 절전 신호 직후 멈추기 전에 잡은 기준점도 복귀 때 걸러집니다.
            if (_invalidateOnSystemSuspend && SystemPower.TransitionCount != _anchorTransitionCount)
            {
                HasTime = false;
                utcNow = default;
                return false;
            }

            double elapsed = Time.realtimeSinceStartupAsDouble - _anchorRealtime;
            DateTime deviceNow = DateTime.UtcNow;
            double deviceElapsed = (deviceNow - _anchorDeviceUtc).TotalSeconds;

            //== 기기 시계가 뒤로 옮겨지면 기기 쪽 나이가 줄어 절전 오차를 막는 MaxAge 가 늦게 작동합니다.
            //== 단조 시계보다 덜 흘렀다면 뒤로 옮긴 것이므로, 기기 쪽 기준을 단조 시계에 맞춰 다시 잡습니다.
            if (deviceElapsed < elapsed - DeviceClockToleranceSeconds)
            {
                _anchorDeviceUtc = deviceNow.AddSeconds(-elapsed);
                deviceElapsed = elapsed;
            }
            if (Math.Max(elapsed, deviceElapsed) > MaxAge.TotalSeconds)
            {
                HasTime = false;
                utcNow = default;
                return false;
            }

            utcNow = _anchorUtc.AddSeconds(elapsed);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_invalidateOnPause)
            {
                AppLifecycle.PauseChanged -= OnPauseChanged;
            }
        }

        #endregion

        #region Private Helpers

        private void OnPauseChanged(bool isPaused)
        {
            if (isPaused)
            {
                Invalidate();
            }
        }

        //== Kind 가 섞이면 시간대만큼 차이가 생깁니다. 시각을 받는 곳은 모두 이 규칙으로 맞춥니다.
        internal static DateTime ToUtc(DateTime value)
        {
            switch (value.Kind)
            {
                case DateTimeKind.Local:
                    return value.ToUniversalTime();
                case DateTimeKind.Unspecified:
                    return DateTime.SpecifyKind(value, DateTimeKind.Utc);
                default:
                    return value;
            }
        }

        #endregion
    }
}
