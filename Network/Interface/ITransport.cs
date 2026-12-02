using System.Threading;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 한 번의 송수신만 맡는 전송 계약입니다. 재시도, 인증, 결과 분류는 NetworkClient 가 맡습니다.
    /// </summary>
    /// <remarks>
    /// 기본 구현은 UnityWebRequestTransport 입니다. 테스트용 가짜 전송이나 다른 HTTP 스택으로 바꿔 넣을 수 있습니다.
    /// 취소되면 OperationCanceledException 을 던지고, 그 밖의 실패는 예외 대신 TransportResponse 로 돌려줘야 합니다.
    /// </remarks>
    public interface ITransport
    {
        /// <summary>요청을 한 번 보내고 원시 응답을 돌려줍니다.</summary>
        UniTask<TransportResponse> SendAsync(TransportRequest request, CancellationToken cancellationToken);
    }
}
