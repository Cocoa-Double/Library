using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Save;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// INetworkClient 의 기본 구현입니다. 요청 하나를 인증, 전송, 분류(필요하면 도달성 확인), 재시도 순서로 처리하고 결과를 돌려줍니다.
    /// </summary>
    /// <remarks>
    /// 처리 규칙은 다음과 같습니다.
    /// <list type="bullet">
    /// <item>요청은 도달성 확인 없이 바로 보냅니다. 연결 오류나 타임아웃이 났을 때만 도달성 모니터로 확인해, 오프라인이면 Offline 으로 바꿉니다. 마지막으로 확인한 상태가 오프라인이면 보내기 전에 다시 확인합니다.</item>
    /// <item>2xx 는 성공이며, 본문을 주입된 ISaveSerializer 로 역직렬화합니다. 본문이 비어 있으면 default 입니다.</item>
    /// <item>5xx, 연결 오류, 타임아웃, 오프라인은 RetryPolicy 에 따라 재시도합니다.</item>
    /// <item>401 은 토큰을 한 번 강제 갱신한 뒤 다시 보내고, 그래도 실패하면 Unauthorized 입니다.</item>
    /// <item>그 밖의 4xx 는 재시도하지 않는 실패입니다. NetworkClientConfig.ClassifyHttpError 로 Suspended 등을 판정할 수 있습니다.</item>
    /// </list>
    /// <para>
    /// SendAsync 는 request 가 null 일 때의 ArgumentNullException 을 빼면 예외를 던지지 않습니다.
    /// 취소도 Canceled 상태의 결과로 돌려주며, 취소는 RequestFailed 를 발생시키지 않습니다.
    /// </para>
    /// <para>
    /// 도달성 모니터의 Changed 를 구독하므로, 클라이언트를 버리기 전에 Dispose 해서 구독을 끊으세요. 모든 메서드는 메인 스레드에서 호출해야 합니다.
    /// </para>
    /// </remarks>
    public sealed class NetworkClient : INetworkClient
    {
        #region Constants

        private const string BuildHeader = "x-client-build";
        private const string ContentTypeHeader = "Content-Type";
        private const string JsonContentType = "application/json";
        private const string AuthorizationHeader = "Authorization";
        private const string BearerPrefix = "Bearer ";

        #endregion

        #region Static Fields

        private static readonly KeyValuePair<string, string> JsonContentTypeHeader = new KeyValuePair<string, string>(ContentTypeHeader, JsonContentType);

        #endregion

        #region Fields

        private readonly NetworkClientConfig _config;
        private readonly ITransport _transport;
        private readonly ISaveSerializer _serializer;
        private readonly IAuthProvider _authProvider;
        private readonly IReachabilityMonitor _reachability;
        private readonly IReachabilityFeedback _reachabilityFeedback;

        //== 토큰은 갱신 전까지 같으므로 "Bearer " 를 붙인 값을 토큰 참조 기준으로 캐시합니다.
        private string _bearerToken;
        private string _bearerHeaderValue;

        private bool _isDisposed;

        #endregion

        #region Events

        public event Action<NetworkError> RequestFailed;
        public event Action<bool> ReachabilityChanged;
        public event Action Unauthorized;
        public event Action<NetworkError> Suspended;

        #endregion

        #region Constructors

        /// <param name="config">서버 주소, 공통 헤더, 기본 정책.</param>
        /// <param name="transport">전송 구현. 예: UnityWebRequestTransport</param>
        /// <param name="serializer">요청 본문 직렬화와 응답 역직렬화에 쓸 직렬화기. 예: NewtonsoftSerializer</param>
        /// <param name="authProvider">인증 공급자. null 이면 인증을 처리하지 않습니다.</param>
        /// <param name="reachability">도달성 모니터. null 이면 확인 없이 바로 보냅니다.</param>
        public NetworkClient(
            NetworkClientConfig config,
            ITransport transport,
            ISaveSerializer serializer,
            IAuthProvider authProvider = null,
            IReachabilityMonitor reachability = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _authProvider = authProvider;
            _reachability = reachability;
            _reachabilityFeedback = reachability as IReachabilityFeedback;

            if (_reachability != null)
            {
                _reachability.Changed += OnReachabilityChanged;
            }
        }

        #endregion

        #region Public API - Convenience

        public UniTask<NetworkResult<TResponse>> GetAsync<TResponse>(string path, bool requiresAuth = true, CancellationToken cancellationToken = default)
        {
            return SendAsync<TResponse>(NetworkRequest.Get(path, requiresAuth), cancellationToken);
        }

        public UniTask<NetworkResult<TResponse>> PostAsync<TResponse>(string path, object body = null, bool requiresAuth = true, CancellationToken cancellationToken = default)
        {
            return SendAsync<TResponse>(NetworkRequest.Post(path, body, requiresAuth), cancellationToken);
        }

        public UniTask<NetworkResult<TResponse>> PutAsync<TResponse>(string path, object body = null, bool requiresAuth = true, CancellationToken cancellationToken = default)
        {
            return SendAsync<TResponse>(NetworkRequest.Put(path, body, requiresAuth), cancellationToken);
        }

        public UniTask<NetworkResult<TResponse>> DeleteAsync<TResponse>(string path, bool requiresAuth = true, CancellationToken cancellationToken = default)
        {
            return SendAsync<TResponse>(NetworkRequest.Delete(path, requiresAuth), cancellationToken);
        }

        #endregion

        #region Public API - Pipeline

        public async UniTask<NetworkResult<TResponse>> SendAsync<TResponse>(NetworkRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            RetryPolicy policy = request.Retry ?? _config.DefaultRetry ?? RetryPolicy.Default;
            bool useAuth = request.RequiresAuth && _authProvider != null;
            bool hasRefreshed = false;

            //== 본문은 재시도해도 같으므로 루프에 들어가기 전에 한 번만 직렬화합니다.
            byte[] body;
            try
            {
                body = SerializeBody(request.Body);
            }
            catch (Exception e)
            {
                return Fail<TResponse>(new NetworkError(NetworkStatus.SerializationError, 0, e.Message, null));
            }

            //== 인증 헤더를 뺀 헤더는 시도마다 같으므로 한 번만 만듭니다.
            List<KeyValuePair<string, string>> baseHeaders = BuildBaseHeaders(request, body);
            string url = CombineUrl(_config.BaseUrl, request.Path);
            int timeoutSeconds = request.TimeoutSeconds > 0 ? request.TimeoutSeconds : _config.DefaultTimeoutSeconds;

            for (int attempt = 1; ; attempt++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Canceled<TResponse>();
                }

                try
                {
                    //== 1) 도달성 확인. 매 요청 확인하면 그만큼 왕복 시간이 더해지므로, 마지막으로 확인한 상태가 오프라인일 때만 미리 확인합니다.
                    //== 오프라인이면 서버로 보내지 않고 재시도 대기로 넘어갑니다. 온라인으로 알려진 동안은 바로 보내고, 연결 오류가 나면 그때 확인합니다.
                    if (_reachability != null && !_reachability.IsOnline && !await CheckOnlineAsync(cancellationToken))
                    {
                        if (policy.CanRetry(NetworkStatus.Offline, attempt))
                        {
                            await DelayAsync(policy, NetworkStatus.Offline, attempt, cancellationToken);
                            continue;
                        }

                        return Fail<TResponse>(new NetworkError(NetworkStatus.Offline, 0, "오프라인", null));
                    }

                    //== 2) 만료된 토큰은 보내기 전에 미리 갱신합니다.
                    if (useAuth && !await EnsureTokenAsync(cancellationToken))
                    {
                        return FailUnauthorized<TResponse>(new NetworkError(NetworkStatus.Unauthorized, 0, "토큰을 확보하지 못했습니다.", null));
                    }

                    //== 3) 전송
                    TransportResponse response = await SendTransportAsync(url, request.Verb, body, timeoutSeconds, baseHeaders, useAuth, cancellationToken);
                    NetworkStatus status = Classify(response, request.RequiresAuth);

                    //== 서버가 응답했다면 온라인이 확실하므로 모니터에 알려, 다음 연결 오류 때까지 확인 요청을 보내지 않게 합니다.
                    if (response.Result == TransportResult.Success || response.Result == TransportResult.HttpError)
                    {
                        _reachabilityFeedback?.ReportReachable();
                    }
                    else if (_reachability != null && (status == NetworkStatus.ConnectionError || status == NetworkStatus.Timeout) && !await CheckOnlineAsync(cancellationToken))
                    {
                        //== 연결 오류는 기기가 끊긴 것인지 서버 쪽 문제인지 모르므로 이때만 확인합니다. 끊겼으면 오프라인으로 바꿔 오프라인 재시도 규칙을 따릅니다.
                        if (policy.CanRetry(NetworkStatus.Offline, attempt))
                        {
                            await DelayAsync(policy, NetworkStatus.Offline, attempt, cancellationToken);
                            continue;
                        }

                        return Fail<TResponse>(new NetworkError(NetworkStatus.Offline, 0, "오프라인", null));
                    }

                    //== 4) 성공이면 역직렬화합니다.
                    if (status == NetworkStatus.Success)
                    {
                        return Deserialize<TResponse>(response);
                    }

                    var error = new NetworkError(status, response.HttpStatusCode, response.Error ?? status.ToString(), response.Body);

                    if (status == NetworkStatus.Suspended)
                    {
                        Raise(Suspended, error, nameof(Suspended));
                        return Fail<TResponse>(error);
                    }

                    //== 5) 401 은 한 번만 강제 갱신하고 다시 보냅니다. 인증 공급자가 없으면 갱신 없이 바로 인증 실패입니다.
                    if (status == NetworkStatus.Unauthorized)
                    {
                        if (useAuth && !hasRefreshed)
                        {
                            hasRefreshed = true;
                            if (await RefreshTokenAsync(cancellationToken))
                            {
                                //== 갱신 재시도는 재시도 횟수에 넣지 않습니다.
                                attempt--;
                                continue;
                            }
                        }

                        return FailUnauthorized<TResponse>(error);
                    }

                    //== 6) 일시적인 실패는 정책에 따라 기다렸다가 다시 보냅니다.
                    if (policy.CanRetry(status, attempt))
                    {
                        await DelayAsync(policy, status, attempt, cancellationToken);
                        continue;
                    }

                    return Fail<TResponse>(error);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return Canceled<TResponse>();
                }
            }
        }

        #endregion

        #region Public API - Lifecycle

        /// <summary>도달성 모니터 구독을 끊습니다. 이후에도 요청은 보낼 수 있지만 ReachabilityChanged 는 더 발생하지 않습니다.</summary>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;

            if (_reachability != null)
            {
                _reachability.Changed -= OnReachabilityChanged;
            }
        }

        #endregion

        #region Private Helpers - Pipeline Steps

        //== 도달성 확인 중 예외는 오프라인으로 봅니다. 호출자의 취소만 그대로 전파합니다.
        private async UniTask<bool> CheckOnlineAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _reachability.CheckAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Log.Warning($"[NetworkClient] 도달성 확인 중 예외 발생: {e.Message}", LogColor.Yellow);
                return false;
            }
        }

        private async UniTask<bool> EnsureTokenAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _authProvider.EnsureValidAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Log.Warning($"[NetworkClient] 토큰 확보 중 예외 발생: {e.Message}", LogColor.Yellow);
                return false;
            }
        }

        private async UniTask<bool> RefreshTokenAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _authProvider.RefreshAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Log.Warning($"[NetworkClient] 토큰 갱신 중 예외 발생: {e.Message}", LogColor.Yellow);
                return false;
            }
        }

        //== 전송 구현이 예상 밖의 예외를 던지면 연결 오류로 보고 재시도 대상에 넣습니다.
        private async UniTask<TransportResponse> SendTransportAsync(
            string url,
            HttpVerb verb,
            byte[] body,
            int timeoutSeconds,
            List<KeyValuePair<string, string>> baseHeaders,
            bool useAuth,
            CancellationToken cancellationToken)
        {
            var transportRequest = new TransportRequest
            {
                Verb = verb,
                Url = url,
                Body = body,
                TimeoutSeconds = timeoutSeconds,
                Headers = WithAuthorization(baseHeaders, useAuth)
            };

            try
            {
                return await _transport.SendAsync(transportRequest, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                return new TransportResponse(TransportResult.ConnectionError, 0, null, e.Message);
            }
        }

        private NetworkResult<TResponse> Deserialize<TResponse>(TransportResponse response)
        {
            if (string.IsNullOrEmpty(response.Body))
            {
                return NetworkResult<TResponse>.Success(default);
            }

            try
            {
                return NetworkResult<TResponse>.Success(_serializer.Deserialize<TResponse>(response.Body));
            }
            catch (Exception e)
            {
                return Fail<TResponse>(new NetworkError(NetworkStatus.SerializationError, response.HttpStatusCode, e.Message, response.Body));
            }
        }

        private static UniTask DelayAsync(RetryPolicy policy, NetworkStatus status, int attempt, CancellationToken cancellationToken)
        {
            float seconds = policy.GetDelaySeconds(status, attempt);
            return UniTask.Delay(TimeSpan.FromSeconds(seconds), ignoreTimeScale: true, cancellationToken: cancellationToken);
        }

        #endregion

        #region Private Helpers - Classification

        private NetworkStatus Classify(TransportResponse response, bool requiresAuth)
        {
            switch (response.Result)
            {
                case TransportResult.Success:
                    return NetworkStatus.Success;
                case TransportResult.Timeout:
                    return NetworkStatus.Timeout;
                case TransportResult.HttpError:
                    return response.HttpStatusCode >= 500
                        ? NetworkStatus.ServerUnavailable
                        : ClassifyClientError(response.HttpStatusCode, response.Body, requiresAuth);
                default:
                    return NetworkStatus.ConnectionError;
            }
        }

        private NetworkStatus ClassifyClientError(long code, string body, bool requiresAuth)
        {
            NetworkStatus status = code == 401 ? NetworkStatus.Unauthorized : NetworkStatus.HttpError;

            Func<long, string, NetworkStatus, NetworkStatus> classifier = _config.ClassifyHttpError;
            if (classifier != null)
            {
                try
                {
                    status = classifier(code, body, status);
                }
                catch (Exception e)
                {
                    Log.Error($"[NetworkClient] ClassifyHttpError 에서 예외 발생: {e}", LogColor.Red);
                }
            }

            //== 오류 응답을 성공이나 취소로 바꿀 수는 없습니다.
            if (status == NetworkStatus.Success || status == NetworkStatus.Canceled)
            {
                status = NetworkStatus.HttpError;
            }

            //== 인증 없이 보낸 요청의 401(예: 로그인 실패)은 세션 만료가 아니므로 Unauthorized 이벤트 대상이 아닙니다.
            if (status == NetworkStatus.Unauthorized && !requiresAuth)
            {
                status = NetworkStatus.HttpError;
            }

            return status;
        }

        #endregion

        #region Private Helpers - Build

        private List<KeyValuePair<string, string>> BuildBaseHeaders(NetworkRequest request, byte[] body)
        {
            //== 들어갈 개수만큼 미리 잡아, 더하는 동안 목록이 늘어나며 복사되지 않게 합니다.
            List<KeyValuePair<string, string>> defaultHeaders = _config.DefaultHeaders;
            int requestHeaderCount = request.Headers != null ? request.Headers.Count : 0;
            var headers = new List<KeyValuePair<string, string>>(defaultHeaders.Count + requestHeaderCount + 3);
            headers.AddRange(defaultHeaders);

            if (!string.IsNullOrEmpty(_config.ClientBuildVersion))
            {
                headers.Add(new KeyValuePair<string, string>(BuildHeader, _config.ClientBuildVersion));
            }

            if (body != null && body.Length > 0)
            {
                headers.Add(JsonContentTypeHeader);
            }

            //== 요청별 헤더는 마지막에 붙여 같은 이름의 공통 헤더를 덮게 합니다.
            if (request.Headers != null)
            {
                headers.AddRange(request.Headers);
            }

            return headers;
        }

        //== 토큰은 갱신 뒤 바뀌므로 시도마다 붙입니다. 인증이 없으면 공통 헤더를 그대로 씁니다.
        private IReadOnlyList<KeyValuePair<string, string>> WithAuthorization(List<KeyValuePair<string, string>> baseHeaders, bool useAuth)
        {
            if (!useAuth)
            {
                return baseHeaders;
            }

            string token = _authProvider.GetAccessToken();
            if (string.IsNullOrEmpty(token))
            {
                return baseHeaders;
            }

            var headers = new List<KeyValuePair<string, string>>(baseHeaders.Count + 1);
            headers.Add(new KeyValuePair<string, string>(AuthorizationHeader, GetBearerHeaderValue(token)));
            headers.AddRange(baseHeaders);
            return headers;
        }

        private string GetBearerHeaderValue(string token)
        {
            if (!ReferenceEquals(token, _bearerToken))
            {
                _bearerHeaderValue = BearerPrefix + token;
                _bearerToken = token;
            }

            return _bearerHeaderValue;
        }

        private byte[] SerializeBody(object body)
        {
            if (body == null)
            {
                return null;
            }

            //== 이미 직렬화된 바이트는 그대로 보냅니다.
            if (body is byte[] raw)
            {
                return raw;
            }

            //== 버퍼를 재사용하는 직렬화기면 UTF-16 문자열을 거치지 않고 바로 UTF-8 로 씁니다.
            //== 본문은 재시도와 전송이 끝날 때까지 쓰므로, 다음 직렬화가 덮어쓸 공용 버퍼 대신 사본을 돌려줍니다.
            if (_serializer is IUtf8SaveSerializer utf8Serializer)
            {
                ArraySegment<byte> segment = utf8Serializer.SerializeToUtf8(body);
                byte[] bytes = new byte[segment.Count];
                Buffer.BlockCopy(segment.Array, segment.Offset, bytes, 0, segment.Count);
                return bytes;
            }

            return Encoding.UTF8.GetBytes(_serializer.Serialize(body));
        }

        private static string CombineUrl(string baseUrl, string path)
        {
            if (string.IsNullOrEmpty(baseUrl))
            {
                return path;
            }

            if (string.IsNullOrEmpty(path))
            {
                return baseUrl;
            }

            bool baseEndsWithSlash = baseUrl[baseUrl.Length - 1] == '/';
            bool pathStartsWithSlash = path[0] == '/';

            if (baseEndsWithSlash && pathStartsWithSlash)
            {
                return baseUrl + path.Substring(1);
            }

            if (!baseEndsWithSlash && !pathStartsWithSlash)
            {
                return baseUrl + "/" + path;
            }

            return baseUrl + path;
        }

        #endregion

        #region Private Helpers - Results & Events

        private static NetworkResult<T> Canceled<T>()
        {
            return NetworkResult<T>.Fail(new NetworkError(NetworkStatus.Canceled, 0, "취소됨", null));
        }

        private NetworkResult<T> Fail<T>(NetworkError error)
        {
            Raise(RequestFailed, error, nameof(RequestFailed));
            return NetworkResult<T>.Fail(error);
        }

        private NetworkResult<T> FailUnauthorized<T>(NetworkError error)
        {
            Action handlers = Unauthorized;
            if (handlers != null)
            {
                Delegate[] list = handlers.GetInvocationList();
                for (int i = 0; i < list.Length; i++)
                {
                    try
                    {
                        ((Action)list[i]).Invoke();
                    }
                    catch (Exception e)
                    {
                        Log.Error($"[NetworkClient] {nameof(Unauthorized)} 구독자에서 예외 발생: {e}", LogColor.Red);
                    }
                }
            }

            return Fail<T>(error);
        }

        //== 구독자 하나의 예외가 나머지 구독자와 파이프라인을 막지 않도록 개별로 호출하고 기록만 합니다.
        //== GetInvocationList 는 배열을 만들지만 실패 이벤트에서만 불리므로 문제되지 않습니다.
        private static void Raise<T>(Action<T> handlers, T arg, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<T>)list[i]).Invoke(arg);
                }
                catch (Exception e)
                {
                    Log.Error($"[NetworkClient] {eventName} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        private void OnReachabilityChanged(bool online)
        {
            Raise(ReachabilityChanged, online, nameof(ReachabilityChanged));
        }

        #endregion
    }
}
