namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 토큰 갱신 핸들러가 돌려주는 결과입니다. 앱이 자기 DTO 로 갱신 엔드포인트를 호출하고 새 토큰을 담아 돌려줍니다.
    /// 라이브러리는 서버의 갱신 응답 형식을 모르므로 이 구조로만 주고받습니다.
    /// </summary>
    public readonly struct AuthRefreshResult
    {
        #region Fields

        private readonly bool _isSuccess;
        private readonly string _accessToken;
        private readonly string _refreshToken;

        #endregion

        #region Properties

        /// <summary>갱신 성공 여부.</summary>
        public bool IsSuccess
        {
            get { return _isSuccess; }
        }

        /// <summary>새 액세스 토큰.</summary>
        public string AccessToken
        {
            get { return _accessToken; }
        }

        /// <summary>새 리프레시 토큰. 서버가 회전하지 않았으면 null 이며, 이때는 기존 값을 그대로 씁니다.</summary>
        public string RefreshToken
        {
            get { return _refreshToken; }
        }

        #endregion

        #region Constructors

        public AuthRefreshResult(bool isSuccess, string accessToken, string refreshToken)
        {
            _isSuccess = isSuccess;
            _accessToken = accessToken;
            _refreshToken = refreshToken;
        }

        #endregion

        #region Factory

        /// <summary>성공 결과. refreshToken 은 서버가 회전했을 때만 넘깁니다.</summary>
        public static AuthRefreshResult Ok(string accessToken, string refreshToken = null)
        {
            return new AuthRefreshResult(true, accessToken, refreshToken);
        }

        /// <summary>실패 결과.</summary>
        public static AuthRefreshResult Fail()
        {
            return new AuthRefreshResult(false, null, null);
        }

        #endregion
    }
}
