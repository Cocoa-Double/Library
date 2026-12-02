namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 리프레시 토큰을 영속 저장하는 계약입니다. 액세스 토큰은 IAuthProvider 가 메모리에만 둡니다.
    /// </summary>
    /// <remarks>
    /// 기본 구현은 PlayerPrefsTokenStore 입니다. 보안이 필요하면 Keychain, Keystore 같은 저장소로 바꿔 넣습니다.
    /// </remarks>
    public interface ITokenStore
    {
        /// <summary>저장된 리프레시 토큰. 없으면 빈 문자열입니다.</summary>
        string GetRefreshToken();

        /// <summary>리프레시 토큰을 저장합니다.</summary>
        void SetRefreshToken(string refreshToken);

        /// <summary>저장된 토큰을 모두 지웁니다.</summary>
        void Clear();
    }
}
