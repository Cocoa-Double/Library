using System;
using System.Threading;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 네트워크 도달성(온라인, 오프라인)을 확인하는 계약입니다.
    /// NetworkClient 는 요청을 먼저 보내고, 연결 오류나 타임아웃이 났을 때 이 모니터로 오프라인인지 가립니다.
    /// 마지막으로 확인한 상태가 오프라인이면 보내기 전에 다시 확인해, 끊긴 동안 실제 서버로 헛요청을 보내지 않습니다.
    /// 구현이 IReachabilityFeedback 도 구현하면 서버 응답을 받을 때마다 온라인으로 알려 줍니다.
    /// </summary>
    /// <remarks>
    /// 확인할 URL, 타임아웃, 캐시 정책은 구현이 정합니다. 지역별 URL(예: 중국)은 앱이 구현에 설정합니다.
    /// </remarks>
    public interface IReachabilityMonitor
    {
        /// <summary>마지막으로 확인한 온라인 상태. 새로 확인하려면 CheckAsync 를 호출합니다.</summary>
        bool IsOnline { get; }

        /// <summary>온라인 상태가 바뀌면 발생합니다. true 면 온라인입니다.</summary>
        event Action<bool> Changed;

        /// <summary>도달성을 확인합니다. 최근 결과가 유효하면 다시 확인하지 않고 그 값을 돌려줍니다.</summary>
        UniTask<bool> CheckAsync(CancellationToken cancellationToken = default);
    }
}
