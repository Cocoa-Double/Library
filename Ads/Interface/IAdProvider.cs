using System;
using System.Threading;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// 광고 SDK 하나를 감싸는 계약입니다. AdManager 가 여러 공급자를 우선순위대로 묶어 씁니다.
    /// </summary>
    /// <remarks>
    /// 기본 구현은 AppLovinMaxProvider(CocoaLib.Ads.AppLovin)와 에디터, 테스트용 SimulatedAdProvider 입니다.
    /// 다른 SDK 를 쓰려면 이 계약을 구현하세요. 모든 메서드는 메인 스레드에서 불리고, 이벤트도 메인 스레드에서 발생시켜야 합니다.
    /// 광고를 로드하다 실패하면 공급자가 스스로 다시 시도하는 것을 전제로 합니다.
    /// </remarks>
    public interface IAdProvider
    {
        /// <summary>공급자 이름. 로그와 결과에 남습니다.</summary>
        string Name { get; }

        /// <summary>SDK 초기화가 끝났는지.</summary>
        bool IsInitialized { get; }

        /// <summary>SDK 를 초기화하고 지원하는 형식의 첫 광고를 로드합니다. 성공하면 true.</summary>
        UniTask<bool> InitializeAsync(CancellationToken cancellationToken);

        /// <summary>이 형식을 지원하는지. 광고 단위 ID 를 주지 않은 형식은 false 입니다.</summary>
        bool Supports(AdFormat format);

        /// <summary>지금 바로 보여 줄 광고가 있는지.</summary>
        bool IsReady(AdFormat format);

        /// <summary>광고를 로드합니다. 이미 로드 중이거나 준비됐으면 아무 일도 하지 않습니다.</summary>
        void Load(AdFormat format);

        /// <summary>광고를 보여 주고, 광고가 닫히면 결과를 돌려줍니다. Rewarded, Closed, NotReady, Failed 중 하나입니다.</summary>
        UniTask<AdShowStatus> ShowAsync(AdFormat format, string placement, CancellationToken cancellationToken);

        /// <summary>광고 노출로 매출이 생겼을 때 발생합니다.</summary>
        event Action<AdRevenue> RevenuePaid;
    }
}
