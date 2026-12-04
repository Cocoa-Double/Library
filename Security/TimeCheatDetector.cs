using System;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 실행 중에 기기 시계를 크게 옮기는 치트를 감지합니다. 방치 보상이나 쿨타임을 앞당기려고 날짜를 돌리는 경우입니다.
    /// </summary>
    /// <remarks>
    /// 검사마다 "기기 시계 - 믿을 수 있는 시각" 차이를 구하고, 직전 검사의 차이와 비교합니다. 정상이라면 두 시계가 같이 흐르므로 차이는 거의 변하지 않습니다.
    /// 차이가 MoveThreshold 넘게 바뀌면 그 사이에 기기 시계를 옮긴 것입니다.
    /// <para>
    /// 처음부터 틀린 시계(차이가 WrongClockThreshold 를 넘음)는 조작인지 설정 실수인지 알 수 없어 감지 대신 WrongClock 결과로만 알립니다. Checked 를 구독해 안내 팝업 같은 대응을 정하세요.
    /// IgnoreCorrection 이 켜져 있으면, 틀린 시계를 맞는 시각으로 고친 것은 옮겼더라도 감지하지 않습니다.
    /// </para>
    /// <para>
    /// 앱이 백그라운드에서 돌아오면 바로 한 번 검사합니다. 모바일에서는 앱을 내린 채로 날짜를 바꾸는 경우가 많기 때문입니다.
    /// 믿을 수 있는 시각을 가져오지 못한 검사는 Unavailable 로 끝나고 직전 차이를 그대로 둡니다. 그래서 시각을 다시 가져온 첫 검사에서 그동안 옮긴 양이 드러납니다.
    /// ServerTimeAnchor 를 쓴다면 SetServerTime 직후 CheckNow 를 불러 주세요. 기준점이 없던 구간 안에서 시계를 옮겼다 되돌리면 주기 검사만으로는 놓칠 수 있습니다.
    /// 시간대 변경과 서머타임은 UTC 를 바꾸지 않아 감지에 영향이 없습니다. 기본 임계값 65분은 사용자가 손으로 시계를 한 시간가량 맞추는 정도와 오차를 넘기기 위한 값입니다.
    /// 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    public sealed class TimeCheatDetector : CheatDetectorBase
    {
        #region Fields

        private readonly ITrustedTimeProvider _provider;
        private Action<TimeCheckResult> _checked;
        private bool _hasLastOffset;
        private double _lastOffsetMinutes;
        private bool _isPauseSubscribed;
        private bool _isChecking;

        #endregion

        #region Properties

        /// <summary>검사와 검사 사이에 시계 차이가 이만큼 넘게 바뀌면 조작으로 봅니다. 기본값 65분.</summary>
        public TimeSpan MoveThreshold { get; set; } = TimeSpan.FromMinutes(65);

        /// <summary>기기 시계와 믿을 수 있는 시각이 이만큼 넘게 다르면 틀린 시계로 봅니다. 기본값 65분.</summary>
        public TimeSpan WrongClockThreshold { get; set; } = TimeSpan.FromMinutes(65);

        /// <summary>틀린 시계를 맞는 시각으로 고친 것은 조작으로 보지 않습니다. 기본값 true.</summary>
        public bool IgnoreCorrection { get; set; } = true;

        /// <summary>마지막 검사 결과.</summary>
        public TimeCheckResult LastResult { get; private set; }

        #endregion

        #region Events

        /// <summary>검사할 때마다 결과와 함께 발생합니다. 틀린 시계 안내처럼 감지가 아닌 결과에 대응할 때 씁니다.</summary>
        public event Action<TimeCheckResult> Checked
        {
            add { _checked += value; }
            remove { _checked -= value; }
        }

        #endregion

        #region Constructors

        /// <param name="provider">기기 시계와 비교할 믿을 수 있는 시각.</param>
        /// <param name="checkIntervalSeconds">주기 검사 간격(초). 기본값 5분. 0 이하면 CheckNow 와 백그라운드 복귀 때만 검사합니다.</param>
        public TimeCheatDetector(ITrustedTimeProvider provider, float checkIntervalSeconds = 300f)
            : base("TimeCheat", checkIntervalSeconds)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        }

        #endregion

        #region Public API

        /// <summary>지금 바로 한 번 검사합니다. 서버 시각을 새로 받은 직후처럼 정확한 비교가 가능한 시점에 부르세요.</summary>
        public TimeCheckResult CheckNow()
        {
            //== Checked 구독자 안에서 다시 부르면 끝없이 돌므로 막습니다.
            if (!IsRunning || _isChecking)
            {
                return TimeCheckResult.Unknown;
            }

            _isChecking = true;
            try
            {
                return CheckCore();
            }
            finally
            {
                _isChecking = false;
            }
        }

        #endregion

        #region Protected API

        protected override void OnStarted()
        {
            _hasLastOffset = false;
            LastResult = TimeCheckResult.Unknown;

            AppLifecycle.PauseChanged += OnPauseChanged;
            _isPauseSubscribed = true;

            //== 시작 시점의 차이를 기준으로 잡아 둡니다. 이미 틀린 시계라면 여기서 WrongClock 이 알려집니다.
            CheckNow();
        }

        protected override void OnStopped()
        {
            if (_isPauseSubscribed)
            {
                AppLifecycle.PauseChanged -= OnPauseChanged;
                _isPauseSubscribed = false;
            }
        }

        protected override void Check()
        {
            CheckNow();
        }

        #endregion

        #region Private Helpers

        private TimeCheckResult CheckCore()
        {
            if (!TryGetTrustedUtc(out DateTime trustedUtc))
            {
                return Finish(TimeCheckResult.Unavailable);
            }

            double offsetMinutes = (DateTime.UtcNow - trustedUtc).TotalMinutes;
            bool isWrongClock = Math.Abs(offsetMinutes) > WrongClockThreshold.TotalMinutes;
            double changeMinutes = offsetMinutes - _lastOffsetMinutes;
            bool isMoved = _hasLastOffset && Math.Abs(changeMinutes) > MoveThreshold.TotalMinutes;

            _lastOffsetMinutes = offsetMinutes;
            _hasLastOffset = true;

            //== 옮긴 뒤의 시계가 맞다면 틀린 시계를 고친 것으로 봅니다.
            bool isCorrection = IgnoreCorrection && !isWrongClock;
            if (isMoved && !isCorrection)
            {
                //== Checked 구독자가 IsDetected 를 바로 볼 수 있도록 먼저 감지 상태로 만듭니다.
                Raise(changeMinutes, $"기기 시계를 {changeMinutes:F0}분 옮김 (현재 차이 {offsetMinutes:F0}분)");
                return Finish(TimeCheckResult.Detected);
            }

            return Finish(isWrongClock ? TimeCheckResult.WrongClock : TimeCheckResult.Passed);
        }

        private void OnPauseChanged(bool isPaused)
        {
            if (!isPaused)
            {
                CheckNow();
            }
        }

        private bool TryGetTrustedUtc(out DateTime trustedUtc)
        {
            try
            {
                if (!_provider.TryGetUtcNow(out trustedUtc))
                {
                    return false;
                }

                trustedUtc = ServerTimeAnchor.ToUtc(trustedUtc);
                return true;
            }
            catch (Exception e)
            {
                Log.Error($"[{Name}] 믿을 수 있는 시각을 가져오다 예외 발생: {e}", LogColor.Red);
                trustedUtc = default;
                return false;
            }
        }

        private TimeCheckResult Finish(TimeCheckResult result)
        {
            LastResult = result;
            InvokeSafely(_checked, result, nameof(Checked));
            return result;
        }

        #endregion
    }
}
