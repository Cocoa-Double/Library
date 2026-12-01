namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 실패한 요청의 상세 정보입니다. 성공한 결과에서는 default 입니다.
    /// </summary>
    public readonly struct NetworkError
    {
        #region Fields

        private readonly NetworkStatus _status;
        private readonly long _httpStatusCode;
        private readonly string _message;
        private readonly string _rawBody;

        #endregion

        #region Properties

        /// <summary>분류된 상태.</summary>
        public NetworkStatus Status
        {
            get { return _status; }
        }

        /// <summary>HTTP 응답 코드. 응답을 받지 못했으면 0.</summary>
        public long HttpStatusCode
        {
            get { return _httpStatusCode; }
        }

        /// <summary>사람이 읽을 수 있는 오류 메시지.</summary>
        public string Message
        {
            get { return _message; }
        }

        /// <summary>서버가 보낸 에러 응답 본문. 서버 에러 포맷을 파싱할 때 씁니다.</summary>
        public string RawBody
        {
            get { return _rawBody; }
        }

        #endregion

        #region Constructors

        public NetworkError(NetworkStatus status, long httpStatusCode, string message, string rawBody)
        {
            _status = status;
            _httpStatusCode = httpStatusCode;
            _message = message;
            _rawBody = rawBody;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return $"[{_status}] HTTP {_httpStatusCode}: {_message}";
        }

        #endregion
    }
}
