using System;
using System.Threading;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 네트워크 통신의 진입점입니다. 도달성 확인, 인증, 전송, 결과 분류, 재시도를 한 파이프라인으로 처리합니다.
    /// </summary>
    /// <remarks>
    /// UI 를 띄우거나 앱을 종료하지 않습니다. 실패는 NetworkResult 와 이벤트로만 알리고, 팝업이나 재로그인 같은 결정은 앱이 합니다.
    /// 다 쓴 클라이언트는 Dispose 해서 도달성 모니터 같은 외부 구독을 끊습니다.
    /// </remarks>
    public interface INetworkClient : IDisposable
    {
        #region Events

        /// <summary>요청이 최종 실패하면 발생합니다. 재시도를 모두 쓴 경우를 포함하고, 취소는 제외합니다.</summary>
        event Action<NetworkError> RequestFailed;

        /// <summary>온라인 상태가 바뀌면 발생합니다. true 면 온라인입니다.</summary>
        event Action<bool> ReachabilityChanged;

        /// <summary>토큰 갱신까지 실패한 인증 실패에서 발생합니다. 앱이 재로그인을 결정합니다.</summary>
        event Action Unauthorized;

        /// <summary>계정 정지를 감지하면 발생합니다. 앱이 정지 안내를 결정합니다.</summary>
        event Action<NetworkError> Suspended;

        #endregion

        #region Public API

        /// <summary>요청 명세대로 보내고 결과를 돌려줍니다. 예외를 던지지 않고 실패도 결과로 돌려줍니다.</summary>
        UniTask<NetworkResult<TResponse>> SendAsync<TResponse>(NetworkRequest request, CancellationToken cancellationToken = default);

        /// <summary>GET 요청을 보냅니다.</summary>
        UniTask<NetworkResult<TResponse>> GetAsync<TResponse>(string path, bool requiresAuth = true, CancellationToken cancellationToken = default);

        /// <summary>POST 요청을 보냅니다. body 는 주입된 직렬화기로 직렬화하며, null 이면 본문 없이 보냅니다.</summary>
        UniTask<NetworkResult<TResponse>> PostAsync<TResponse>(string path, object body = null, bool requiresAuth = true, CancellationToken cancellationToken = default);

        /// <summary>PUT 요청을 보냅니다. body 는 주입된 직렬화기로 직렬화하며, null 이면 본문 없이 보냅니다.</summary>
        UniTask<NetworkResult<TResponse>> PutAsync<TResponse>(string path, object body = null, bool requiresAuth = true, CancellationToken cancellationToken = default);

        /// <summary>DELETE 요청을 보냅니다.</summary>
        UniTask<NetworkResult<TResponse>> DeleteAsync<TResponse>(string path, bool requiresAuth = true, CancellationToken cancellationToken = default);

        #endregion
    }
}
