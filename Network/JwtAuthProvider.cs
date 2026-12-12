using System;
using System.Threading;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// IAuthProvider 의 기본 구현입니다. JWT 만료를 검사해 미리 갱신하고, 401 에 대응해 갱신하며, 동시에 들어온 갱신 요청은 한 번만 수행합니다.
    /// </summary>
    /// <remarks>
    /// 실제 갱신 엔드포인트 호출은 앱이 넘긴 refreshHandler 가 합니다. 라이브러리는 서버 DTO 를 모르고, NetworkClient 와 순환 의존도 생기지 않습니다.
    /// 액세스 토큰은 메모리에, 리프레시 토큰은 ITokenStore 에 둡니다. 로그인에 성공하면 SetTokens, 로그아웃하면 ClearTokens 를 호출하세요.
    /// <para>
    /// 진행 중인 갱신은 어느 한 호출자의 취소에 묶이지 않습니다. 취소한 호출자만 OperationCanceledException 을 받고, 갱신은 계속되어 다른 호출자가 결과를 받습니다.
    /// 대신 갱신 자체에 refreshTimeoutSeconds 제한을 두어, 핸들러가 끝나지 않아도 모든 인증 요청이 함께 멈추지 않게 합니다.
    /// </para>
    /// <para>
    /// 갱신 도중 SetTokens 나 ClearTokens 가 불리면 그 갱신은 취소되고, 나중에 결과가 와도 토큰에 반영하지 않습니다.
    /// 로그아웃 직후 늦게 끝난 갱신이 세션을 되살리는 일을 막기 위해서입니다.
    /// 이때 갱신을 기다리던 호출자는 그 시점에 토큰이 있는지를 결과로 받습니다. 재로그인했다면 새 토큰으로 다시 보내고, 로그아웃했다면 실패합니다.
    /// </para>
    /// <para>모든 메서드는 메인 스레드에서 호출해야 합니다.</para>
    /// </remarks>
    public sealed class JwtAuthProvider : IAuthProvider
    {
        #region Fields

        private readonly ITokenStore _store;
        private readonly Func<string, CancellationToken, UniTask<AuthRefreshResult>> _refreshHandler;
        private readonly int _expirySkewSeconds;
        private readonly int _refreshTimeoutSeconds;

        private string _accessToken = string.Empty;

        //== 만료 시각을 토큰 참조 기준으로 캐시합니다. 토큰은 갱신 전까지 같으므로 요청마다 base64 와 JSON 을 다시 풀지 않습니다.
        private string _expiryToken;
        private bool _hasExpiry;
        private long _expiryUnixSeconds;

        //== 토큰을 바꿀 때마다 올리는 값. 갱신을 시작한 시점과 다르면 결과를 버립니다.
        private int _sessionVersion;

        //== 진행 중인 갱신. UniTaskCompletionSource 는 완료 전에도 여러 호출자가 함께 기다릴 수 있습니다.
        //== (Preserve 는 완료 전에 두 번째 await 가 붙으면 예외가 나므로 쓰지 않습니다.)
        private UniTaskCompletionSource<bool> _refreshSource;
        private CancellationTokenSource _refreshCts;

        #endregion

        #region Constructors

        /// <param name="store">리프레시 토큰 저장소. 예: PlayerPrefsTokenStore</param>
        /// <param name="refreshHandler">리프레시 토큰으로 갱신 엔드포인트를 호출해 새 토큰을 돌려주는 앱의 함수.</param>
        /// <param name="expirySkewSeconds">만료 여유 시간(초). 실제 만료보다 이만큼 먼저 갱신합니다.</param>
        /// <param name="refreshTimeoutSeconds">갱신 한 번의 제한 시간(초). 넘으면 핸들러에 취소를 알리고 실패로 끝냅니다. 0 이하면 제한하지 않습니다.</param>
        public JwtAuthProvider(
            ITokenStore store,
            Func<string, CancellationToken, UniTask<AuthRefreshResult>> refreshHandler,
            int expirySkewSeconds = 30,
            int refreshTimeoutSeconds = 30)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _refreshHandler = refreshHandler ?? throw new ArgumentNullException(nameof(refreshHandler));
            _expirySkewSeconds = expirySkewSeconds;
            _refreshTimeoutSeconds = refreshTimeoutSeconds;
        }

        #endregion

        #region Public API - Token Management

        /// <summary>로그인에 성공한 뒤 토큰을 설정합니다. 진행 중이던 갱신은 취소됩니다.</summary>
        public void SetTokens(string accessToken, string refreshToken)
        {
            //== 토큰을 먼저 바꿔 둡니다. 취소 콜백이 동기로 실행돼도 기다리던 호출자가 새 토큰 기준으로 결과를 받습니다.
            _accessToken = accessToken ?? string.Empty;
            _store.SetRefreshToken(refreshToken);
            InvalidateRefresh();
        }

        /// <summary>로그아웃할 때 메모리와 저장소의 토큰을 모두 지웁니다. 진행 중이던 갱신은 취소됩니다.</summary>
        public void ClearTokens()
        {
            _accessToken = string.Empty;
            _store.Clear();
            InvalidateRefresh();
        }

        #endregion

        #region Public API - IAuthProvider

        public string GetAccessToken()
        {
            return _accessToken;
        }

        public UniTask<bool> EnsureValidAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<bool>(cancellationToken);
            }

            if (!string.IsNullOrEmpty(_accessToken) && !IsAccessTokenExpired())
            {
                return UniTask.FromResult(true);
            }

            //== 토큰이 없거나 만료가 가까우면 갱신합니다. 리프레시 토큰이 없으면 갱신할 방법이 없습니다.
            if (string.IsNullOrEmpty(_store.GetRefreshToken()))
            {
                return UniTask.FromResult(false);
            }

            return RefreshAsync(cancellationToken);
        }

        public UniTask<bool> RefreshAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UniTask.FromCanceled<bool>(cancellationToken);
            }

            //== 이미 갱신 중이면 그 작업을 함께 기다립니다. 동시에 온 401 여러 개를 한 번의 갱신으로 합칩니다.
            //== 갱신이 동기로 끝나면 RunRefreshAsync 가 필드를 이미 비웠을 수 있으므로 지역 변수로 돌려줍니다.
            UniTaskCompletionSource<bool> source = _refreshSource;
            if (source == null)
            {
                source = new UniTaskCompletionSource<bool>();
                CancellationTokenSource cts = new CancellationTokenSource();

                //== CancelAfter 는 스레드 풀 타이머에서 취소해 이어지는 코드가 메인 스레드를 벗어날 수 있으므로, PlayerLoop 에서 취소하는 CancelAfterSlim 을 씁니다.
                IDisposable timeout = _refreshTimeoutSeconds > 0
                    ? cts.CancelAfterSlim(TimeSpan.FromSeconds(_refreshTimeoutSeconds), DelayType.Realtime)
                    : null;

                _refreshSource = source;
                _refreshCts = cts;
                RunRefreshAsync(source, cts, timeout, _sessionVersion).Forget();
            }

            return source.Task.AttachExternalCancellation(cancellationToken);
        }

        #endregion

        #region Private Helpers

        //== JwtHelper.IsExpired 와 같은 판정입니다. 만료 시각을 읽지 못한 토큰은 만료로 봅니다.
        private bool IsAccessTokenExpired()
        {
            string token = _accessToken;
            if (!ReferenceEquals(token, _expiryToken))
            {
                _hasExpiry = JwtHelper.TryGetExpiry(token, out _expiryUnixSeconds);
                _expiryToken = token;
            }

            if (!_hasExpiry)
            {
                return true;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return _expiryUnixSeconds <= now + _expirySkewSeconds;
        }

        private async UniTaskVoid RunRefreshAsync(UniTaskCompletionSource<bool> source, CancellationTokenSource cts, IDisposable timeout, int version)
        {
            bool isValid = await RefreshCoreAsync(cts.Token, version);
            timeout?.Dispose();

            //== InvalidateRefresh 가 이미 떼어 냈다면 그 뒤 새 갱신이 시작됐을 수 있으므로, 자기 갱신일 때만 정리합니다.
            if (_refreshSource == source)
            {
                _refreshSource = null;
                _refreshCts = null;
                cts.Dispose();
            }

            source.TrySetResult(isValid);
        }

        private async UniTask<bool> RefreshCoreAsync(CancellationToken cancellationToken, int version)
        {
            string refreshToken;
            AuthRefreshResult result;

            try
            {
                refreshToken = _store.GetRefreshToken();
                if (string.IsNullOrEmpty(refreshToken))
                {
                    return false;
                }

                result = await _refreshHandler(refreshToken, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                //== 시간 초과이거나 SetTokens, ClearTokens 로 무효화된 경우입니다. 무효화였다면 아래에서 지금 토큰으로 판정합니다.
                result = AuthRefreshResult.Fail();
            }
            catch (Exception e)
            {
                Log.Warning($"[JwtAuthProvider] 토큰 갱신 핸들러에서 예외 발생: {e}", LogColor.Yellow);
                result = AuthRefreshResult.Fail();
            }

            //== 그 사이 로그인이나 로그아웃으로 토큰이 바뀌었으면 이 결과는 낡았습니다. 지금 토큰이 있는지로 대답합니다.
            if (version != _sessionVersion)
            {
                return !string.IsNullOrEmpty(_accessToken);
            }

            if (!result.IsSuccess || string.IsNullOrEmpty(result.AccessToken))
            {
                return false;
            }

            _accessToken = result.AccessToken;

            //== 리프레시 토큰은 서버가 회전했을 때만 저장합니다.
            if (!string.IsNullOrEmpty(result.RefreshToken))
            {
                _store.SetRefreshToken(result.RefreshToken);
            }

            return true;
        }

        //== 진행 중인 갱신을 떼어 내고 취소한 뒤, 결과를 무시하도록 세대를 올립니다. 다음 RefreshAsync 는 새 갱신을 시작합니다.
        private void InvalidateRefresh()
        {
            _sessionVersion++;

            //== 취소 콜백이 동기로 RunRefreshAsync 끝까지 실행될 수 있으므로, 상태를 먼저 떼어 낸 뒤 취소합니다.
            //== 떼어 낸 CancellationTokenSource 는 핸들러가 아직 토큰을 쥐고 있을 수 있어 Dispose 하지 않습니다. 타이머를 쓰지 않으므로 GC 로 충분합니다.
            CancellationTokenSource cts = _refreshCts;
            _refreshCts = null;
            _refreshSource = null;
            cts?.Cancel();
        }

        #endregion
    }
}
