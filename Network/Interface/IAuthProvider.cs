using System.Threading;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 인증 토큰을 공급하고 갱신하는 계약입니다. NetworkClient 는 이 계약만 알고, 만료 검사나 갱신 방식은 구현이 정합니다.
    /// </summary>
    /// <remarks>
    /// NetworkClient 는 다음 순서로 씁니다.
    /// <list type="number">
    /// <item>인증이 필요한 요청을 보내기 전에 EnsureValidAsync 로 만료된 토큰을 미리 갱신합니다.</item>
    /// <item>GetAccessToken 값을 Bearer 토큰으로 Authorization 헤더에 붙입니다.</item>
    /// <item>그래도 401 이 오면 RefreshAsync 로 한 번 강제 갱신하고 다시 보냅니다.</item>
    /// </list>
    /// </remarks>
    public interface IAuthProvider
    {
        /// <summary>현재 액세스 토큰. 없으면 null 이나 빈 문자열입니다.</summary>
        string GetAccessToken();

        /// <summary>쓸 수 있는 토큰이 있도록 보장합니다. 만료됐으면 갱신을 시도합니다. 최종적으로 토큰이 있으면 true.</summary>
        UniTask<bool> EnsureValidAsync(CancellationToken cancellationToken);

        /// <summary>토큰을 강제로 갱신합니다. 401 에 대응할 때 씁니다. 성공하면 true.</summary>
        UniTask<bool> RefreshAsync(CancellationToken cancellationToken);
    }
}
