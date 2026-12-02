using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 받은 등록 토큰을 서버 등으로 보내는 계약입니다. PushManager 에 넘기지 않으면 TokenChanged 이벤트만 발생합니다.
    /// </summary>
    /// <remarks>
    /// 같은 토큰이 여러 번 와도 다시 보내지 않는 등의 정책은 구현이 정합니다. 실패는 예외 대신 로그로 남기는 것을 권장합니다.
    /// </remarks>
    public interface IPushTokenSink
    {
        /// <summary>토큰을 보냅니다.</summary>
        UniTask SendAsync(string token);
    }
}
