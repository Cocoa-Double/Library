using System;
using System.Threading;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// 실제 광고 없이 결과만 흉내 내는 공급자입니다. 에디터, 개발 빌드, 테스트에서 광고 흐름을 확인할 때 씁니다.
    /// </summary>
    /// <remarks>
    /// 항상 준비돼 있고, ShowAsync 는 ShowDuration 만큼 기다린 뒤 NextResult 를 돌려줍니다.
    /// NextResult 를 Closed 나 Failed 로 바꿔 보상을 받지 못한 경우의 처리를 확인할 수 있습니다.
    /// 릴리스 빌드에 넣으면 광고 없이 보상이 나가므로, 실제 공급자 뒤에 두거나 개발 빌드에서만 추가하세요.
    /// </remarks>
    public sealed class SimulatedAdProvider : IAdProvider
    {
        #region Events

#pragma warning disable 67
        //== 흉내 광고는 매출이 없어 발생시키지 않습니다.
        public event Action<AdRevenue> RevenuePaid;
#pragma warning restore 67

        #endregion

        #region Properties

        public string Name
        {
            get { return "Simulated"; }
        }

        public bool IsInitialized { get; private set; }

        /// <summary>다음 ShowAsync 가 돌려줄 결과. 기본값 Rewarded.</summary>
        public AdShowStatus NextResult { get; set; } = AdShowStatus.Rewarded;

        /// <summary>광고를 보는 척 기다리는 시간. 기본값 1초.</summary>
        public TimeSpan ShowDuration { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>false 면 준비되지 않은 것처럼 굴어 NotReady 흐름을 확인할 수 있습니다. 기본값 true.</summary>
        public bool IsAvailable { get; set; } = true;

        #endregion

        #region Public API

        public UniTask<bool> InitializeAsync(CancellationToken cancellationToken)
        {
            IsInitialized = true;
            return UniTask.FromResult(true);
        }

        public bool Supports(AdFormat format)
        {
            return true;
        }

        public bool IsReady(AdFormat format)
        {
            return IsAvailable;
        }

        public void Load(AdFormat format)
        {
        }

        public async UniTask<AdShowStatus> ShowAsync(AdFormat format, string placement, CancellationToken cancellationToken)
        {
            if (!IsAvailable)
            {
                return AdShowStatus.NotReady;
            }

            Log.Info($"[SimulatedAdProvider] {format} '{placement}' 흉내 광고 {ShowDuration.TotalSeconds:F1}초");
            await UniTask.Delay(ShowDuration, DelayType.Realtime, PlayerLoopTiming.Update, cancellationToken);

            //== 전면 광고에는 보상이 없으므로 Rewarded 를 Closed 로 바꿉니다.
            return format == AdFormat.Interstitial && NextResult == AdShowStatus.Rewarded ? AdShowStatus.Closed : NextResult;
        }

        #endregion
    }
}
