using System.Collections.Generic;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 요청 하나의 명세와 이어 쓰는 빌더입니다.
    /// <code>
    /// NetworkRequest.Post("/shop/purchase", receipt).WithTimeout(20).WithRetry(RetryPolicy.None)
    /// </code>
    /// </summary>
    /// <remarks>
    /// Body 에는 직렬화하기 전의 객체를 담습니다. NetworkClient 가 보낼 때 주입된 직렬화기로 한 번만 직렬화합니다.
    /// byte[] 를 넣으면 이미 직렬화된 것으로 보고 그대로 보냅니다.
    /// With 로 시작하는 메서드는 모두 같은 인스턴스를 돌려주므로 이어 써도 추가 할당이 없습니다.
    /// </remarks>
    public sealed class NetworkRequest
    {
        #region Fields

        private List<KeyValuePair<string, string>> _headers;

        #endregion

        #region Properties

        /// <summary>HTTP 메서드.</summary>
        public HttpVerb Verb { get; }

        /// <summary>BaseUrl 뒤에 붙일 상대 경로. 예: "/account"</summary>
        public string Path { get; }

        /// <summary>직렬화하기 전의 본문 객체. 없으면 null, byte[] 면 그대로 보냅니다.</summary>
        public object Body { get; private set; }

        /// <summary>true 면 토큰을 확보해 Authorization 헤더를 붙입니다.</summary>
        public bool RequiresAuth { get; private set; }

        /// <summary>타임아웃(초). 0 이면 NetworkClientConfig.DefaultTimeoutSeconds 를 씁니다.</summary>
        public int TimeoutSeconds { get; private set; }

        /// <summary>이 요청에만 쓸 재시도 정책. null 이면 NetworkClientConfig.DefaultRetry 를 씁니다.</summary>
        public RetryPolicy Retry { get; private set; }

        /// <summary>이 요청에만 붙일 헤더. 없으면 null.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Headers
        {
            get { return _headers; }
        }

        #endregion

        #region Constructors

        public NetworkRequest(HttpVerb verb, string path, object body = null, bool requiresAuth = true)
        {
            Verb = verb;
            Path = path;
            Body = body;
            RequiresAuth = requiresAuth;
        }

        #endregion

        #region Factory

        /// <summary>GET 요청.</summary>
        public static NetworkRequest Get(string path, bool requiresAuth = true)
        {
            return new NetworkRequest(HttpVerb.Get, path, null, requiresAuth);
        }

        /// <summary>POST 요청. body 는 직렬화하기 전의 객체입니다.</summary>
        public static NetworkRequest Post(string path, object body = null, bool requiresAuth = true)
        {
            return new NetworkRequest(HttpVerb.Post, path, body, requiresAuth);
        }

        /// <summary>PUT 요청. body 는 직렬화하기 전의 객체입니다.</summary>
        public static NetworkRequest Put(string path, object body = null, bool requiresAuth = true)
        {
            return new NetworkRequest(HttpVerb.Put, path, body, requiresAuth);
        }

        /// <summary>DELETE 요청.</summary>
        public static NetworkRequest Delete(string path, bool requiresAuth = true)
        {
            return new NetworkRequest(HttpVerb.Delete, path, null, requiresAuth);
        }

        #endregion

        #region Fluent Builder

        /// <summary>본문 객체를 설정합니다.</summary>
        public NetworkRequest WithBody(object body)
        {
            Body = body;
            return this;
        }

        /// <summary>타임아웃(초)을 설정합니다.</summary>
        public NetworkRequest WithTimeout(int seconds)
        {
            TimeoutSeconds = seconds;
            return this;
        }

        /// <summary>재시도 정책을 설정합니다.</summary>
        public NetworkRequest WithRetry(RetryPolicy policy)
        {
            Retry = policy;
            return this;
        }

        /// <summary>나머지는 기본값으로 두고 최대 시도 횟수만 설정합니다.</summary>
        public NetworkRequest WithRetry(int maxAttempts)
        {
            Retry = new RetryPolicy { MaxAttempts = maxAttempts };
            return this;
        }

        /// <summary>인증이 필요한지 설정합니다.</summary>
        public NetworkRequest WithAuth(bool requiresAuth = true)
        {
            RequiresAuth = requiresAuth;
            return this;
        }

        /// <summary>인증 없이 보내도록 설정합니다.</summary>
        public NetworkRequest NoAuth()
        {
            RequiresAuth = false;
            return this;
        }

        /// <summary>이 요청에만 헤더를 추가합니다. 같은 이름의 기본 헤더보다 나중에 적용됩니다.</summary>
        public NetworkRequest WithHeader(string key, string value)
        {
            if (_headers == null)
            {
                _headers = new List<KeyValuePair<string, string>>();
            }

            _headers.Add(new KeyValuePair<string, string>(key, value));
            return this;
        }

        #endregion
    }
}
