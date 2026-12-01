namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 네트워크 요청 결과입니다. 실패를 null 이나 예외 대신 상태로 돌려줍니다.
    /// 호출하는 쪽은 IsSuccess 나 Outcome 으로 분기하고, 실패 사유는 Error 로 확인합니다.
    /// </summary>
    public readonly struct NetworkResult<T>
    {
        #region Fields

        private readonly NetworkStatus _status;
        private readonly T _value;
        private readonly NetworkError _error;

        #endregion

        #region Properties

        /// <summary>결과 상태.</summary>
        public NetworkStatus Status
        {
            get { return _status; }
        }

        /// <summary>성공 시 역직렬화된 응답. 실패 시 default.</summary>
        public T Value
        {
            get { return _value; }
        }

        /// <summary>실패 상세. 성공 시 default.</summary>
        public NetworkError Error
        {
            get { return _error; }
        }

        /// <summary>성공 여부.</summary>
        public bool IsSuccess
        {
            get { return _status == NetworkStatus.Success; }
        }

        /// <summary>실패 시 HTTP 응답 코드. 성공했거나 응답을 받지 못했으면 0.</summary>
        public long HttpStatusCode
        {
            get { return _error.HttpStatusCode; }
        }

        /// <summary>성공, 실패, 에러 세 갈래 분류.</summary>
        public NetworkOutcome Outcome
        {
            get { return ToOutcome(_status); }
        }

        /// <summary>서버가 요청을 거부한 실패인지.</summary>
        public bool IsFailure
        {
            get { return Outcome == NetworkOutcome.Failure; }
        }

        /// <summary>통신이나 시스템 문제로 인한 에러인지.</summary>
        public bool IsError
        {
            get { return Outcome == NetworkOutcome.Error; }
        }

        #endregion

        #region Constructors

        private NetworkResult(NetworkStatus status, T value, NetworkError error)
        {
            _status = status;
            _value = value;
            _error = error;
        }

        #endregion

        #region Factory

        /// <summary>성공 결과를 만듭니다.</summary>
        public static NetworkResult<T> Success(T value)
        {
            return new NetworkResult<T>(NetworkStatus.Success, value, default);
        }

        /// <summary>실패 결과를 만듭니다. 상태는 error.Status 를 따릅니다.</summary>
        public static NetworkResult<T> Fail(NetworkError error)
        {
            return new NetworkResult<T>(error.Status, default, error);
        }

        #endregion

        #region Public API

        /// <summary>성공이면 값을, 아니면 fallback 을 돌려줍니다.</summary>
        public T GetValueOrDefault(T fallback = default)
        {
            return _status == NetworkStatus.Success ? _value : fallback;
        }

        public override string ToString()
        {
            return _status == NetworkStatus.Success ? "Success" : _error.ToString();
        }

        #endregion

        #region Private Helpers

        //== 서버가 명확히 거부한 4xx 계열은 Failure, 나머지 실패는 통신이나 시스템 문제로 보고 Error 로 묶습니다.
        private static NetworkOutcome ToOutcome(NetworkStatus status)
        {
            switch (status)
            {
                case NetworkStatus.Success:
                    return NetworkOutcome.Success;
                case NetworkStatus.HttpError:
                case NetworkStatus.Unauthorized:
                case NetworkStatus.Suspended:
                    return NetworkOutcome.Failure;
                default:
                    return NetworkOutcome.Error;
            }
        }

        #endregion
    }
}
