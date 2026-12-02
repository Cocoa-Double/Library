namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 전송 계층의 저수준 결과입니다. UnityWebRequest.Result 에 대응합니다.
    /// </summary>
    public enum TransportResult
    {
        //== HTTP 2xx 응답을 받았습니다.
        Success,

        //== HTTP 오류 응답(4xx, 5xx)을 받았습니다. 코드는 HttpStatusCode 에 있습니다.
        HttpError,

        //== 연결에 실패했습니다.
        ConnectionError,

        //== 응답 데이터를 처리하지 못했습니다.
        DataError,

        //== 시간이 초과됐습니다.
        Timeout
    }

    /// <summary>
    /// 전송 계층이 돌려주는 원시 응답입니다.
    /// </summary>
    public readonly struct TransportResponse
    {
        #region Fields

        private readonly TransportResult _result;
        private readonly long _httpStatusCode;
        private readonly string _body;
        private readonly string _error;

        #endregion

        #region Properties

        /// <summary>전송 결과 분류.</summary>
        public TransportResult Result
        {
            get { return _result; }
        }

        /// <summary>HTTP 응답 코드. 응답을 받지 못했으면 0.</summary>
        public long HttpStatusCode
        {
            get { return _httpStatusCode; }
        }

        /// <summary>응답 본문. 성공 응답과 에러 응답 모두 담습니다.</summary>
        public string Body
        {
            get { return _body; }
        }

        /// <summary>전송 오류 메시지. 없으면 null.</summary>
        public string Error
        {
            get { return _error; }
        }

        #endregion

        #region Constructors

        public TransportResponse(TransportResult result, long httpStatusCode, string body, string error)
        {
            _result = result;
            _httpStatusCode = httpStatusCode;
            _body = body;
            _error = error;
        }

        #endregion
    }
}
