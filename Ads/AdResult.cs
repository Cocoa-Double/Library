using System;

namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// 광고 보여 주기 요청 한 번의 결과입니다.
    /// </summary>
    public readonly struct AdResult
    {
        #region Fields

        private readonly AdShowStatus _status;
        private readonly AdFormat _format;
        private readonly string _placement;
        private readonly string _provider;
        private readonly TimeSpan _remainingCooldown;

        #endregion

        #region Properties

        /// <summary>결과 상태.</summary>
        public AdShowStatus Status
        {
            get { return _status; }
        }

        /// <summary>광고 형식.</summary>
        public AdFormat Format
        {
            get { return _format; }
        }

        /// <summary>요청한 배치 위치. 예: "stage_reward"</summary>
        public string Placement
        {
            get { return _placement ?? string.Empty; }
        }

        /// <summary>광고를 띄운 공급자 이름. 띄우지 않았으면 비어 있습니다.</summary>
        public string Provider
        {
            get { return _provider ?? string.Empty; }
        }

        /// <summary>CoolingDown 일 때 남은 대기 시간.</summary>
        public TimeSpan RemainingCooldown
        {
            get { return _remainingCooldown; }
        }

        /// <summary>보상을 줘야 하는지. 보상형 광고를 끝까지 봤거나, 광고 제거 상태에서 보상형을 요청했으면 true 입니다.</summary>
        public bool ShouldGrantReward
        {
            get { return _format == AdFormat.Rewarded && (_status == AdShowStatus.Rewarded || _status == AdShowStatus.AdFree); }
        }

        #endregion

        #region Constructors

        public AdResult(AdShowStatus status, AdFormat format, string placement, string provider = null, TimeSpan remainingCooldown = default)
        {
            _status = status;
            _format = format;
            _placement = placement;
            _provider = provider;
            _remainingCooldown = remainingCooldown;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return _status == AdShowStatus.CoolingDown
                ? $"{_format} '{Placement}': {_status} ({_remainingCooldown.TotalSeconds:F0}초 남음)"
                : $"{_format} '{Placement}': {_status} {Provider}";
        }

        #endregion
    }
}
