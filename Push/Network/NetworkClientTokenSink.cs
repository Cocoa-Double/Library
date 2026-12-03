using System;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Network;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 받은 등록 토큰을 INetworkClient 로 POST 하는 기본 전송입니다. 같은 토큰은 다시 보내지 않고, 실패하면 NetworkClient 의 재시도 정책을 따릅니다.
    /// </summary>
    /// <remarks>
    /// 본문은 { "token": "..." } 입니다. 서버 스키마가 다르면 IPushTokenSink 를 직접 구현하세요.
    /// <para>
    /// 토큰은 보통 로그인 전, 앱 시작 직후에 옵니다. 인증이 필요한 엔드포인트라면 그때의 전송은 실패하므로,
    /// 로그인한 뒤 PushManager.ResendTokenAsync 로 다시 보내세요. 계정을 바꿔 같은 토큰을 다시 등록해야 하면 먼저 ResetSentToken 을 부릅니다.
    /// </para>
    /// <para>
    /// 보내는 기록은 메모리에만 있어 앱을 다시 실행하면 처음부터 보냅니다. 보내는 중에 다른 토큰이 오면 그 토큰도 보내되,
    /// 늦게 끝난 옛 토큰의 결과가 마지막 기록을 덮지 않게 가장 최근 토큰일 때만 기록합니다. 모든 메서드는 메인 스레드에서 호출해야 합니다.
    /// </para>
    /// </remarks>
    public sealed class NetworkClientTokenSink : IPushTokenSink
    {
        #region Nested Types

        [Serializable]
        private sealed class TokenPayload
        {
            public string token;
        }

        //== 응답 본문을 쓰지 않으므로 비어 있는 DTO 로 받습니다.
        [Serializable]
        private sealed class EmptyResponse
        {
        }

        #endregion

        #region Fields

        private readonly INetworkClient _client;
        private readonly string _path;
        private readonly bool _requiresAuth;

        //== 서버에 등록됐다고 확인한 마지막 토큰, 가장 최근에 받은 토큰, 지금 보내는 중인 토큰.
        private string _lastSentToken;
        private string _latestToken;
        private string _sendingToken;

        #endregion

        #region Constructors

        /// <param name="client">보낼 때 쓸 네트워크 클라이언트.</param>
        /// <param name="path">토큰 등록 엔드포인트 경로. 예: "/push/register"</param>
        /// <param name="requiresAuth">엔드포인트에 인증이 필요한지. 로그인 전에도 등록할 수 있는 엔드포인트면 false 로 둡니다.</param>
        public NetworkClientTokenSink(INetworkClient client, string path, bool requiresAuth = true)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("경로가 비어 있습니다.", nameof(path));
            }

            _client = client ?? throw new ArgumentNullException(nameof(client));
            _path = path;
            _requiresAuth = requiresAuth;
        }

        #endregion

        #region Public API

        public async UniTask SendAsync(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            _latestToken = token;

            //== 이미 등록했거나 지금 보내는 중인 토큰이면 건너뜁니다.
            if (token == _lastSentToken || token == _sendingToken)
            {
                return;
            }

            _sendingToken = token;
            try
            {
                NetworkResult<EmptyResponse> result = await _client.PostAsync<EmptyResponse>(_path, new TokenPayload { token = token }, _requiresAuth);
                if (!result.IsSuccess)
                {
                    Log.Warning($"[NetworkClientTokenSink] 토큰 전송 실패: {result.Error}", LogColor.Yellow);
                    return;
                }

                //== 그 사이 더 새 토큰이 왔다면 이 결과로 기록을 덮지 않습니다.
                if (token == _latestToken)
                {
                    _lastSentToken = token;
                }
            }
            finally
            {
                if (_sendingToken == token)
                {
                    _sendingToken = null;
                }
            }
        }

        /// <summary>등록 기록을 지웁니다. 다음 SendAsync 는 같은 토큰이라도 다시 보냅니다.</summary>
        public void ResetSentToken()
        {
            _lastSentToken = null;
        }

        #endregion
    }
}
