using System;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Network;
using Cocoa.Lib.Util;

namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 비정상 종료 보고서를 INetworkClient 로 POST 하는 기본 전송입니다.
    /// </summary>
    /// <remarks>
    /// 본문은 보고서 정보와 세션 로그 전체를 담은 JSON 입니다.
    /// { "reportId", "kind", "reason", "sessionId", "startedAtUtc", "detectedAtUtc", "appVersion", "unityVersion", "platform", "deviceModel", "operatingSystem", "log" }
    /// 시각은 ISO 8601(UTC) 문자열입니다. 서버 스키마가 다르면 ICrashLogSender 를 직접 구현하세요.
    /// 로그는 끝에서부터 MaxLogBytes(기본 256KB)만 보냅니다. 크래시 원인은 보통 끝에 있고, 서버 본문 크기 제한(nginx 기본 1MB 등)에 걸려 계속 실패하는 것을 막습니다.
    /// 로그에 계정 ID, 토큰 같은 값이 찍힐 수 있다면 Redactor 로 지운 뒤 보내세요.
    /// <para>
    /// 비정상 종료 직후 실행은 로그인 전일 수 있어 기본값은 인증 없이 보냅니다. 인증이 필요한 엔드포인트라면 requiresAuth 를 켜고, 로그인한 뒤 CrashReporter.SendPending 을 다시 부르세요.
    /// 재시도는 NetworkClient 의 정책을 따르고, 실패한 보고서는 CrashReporter 가 남겨 두었다가 다음 실행에서 다시 보냅니다.
    /// 메인 스레드에서 호출해야 합니다.
    /// </para>
    /// </remarks>
    public sealed class NetworkCrashLogSender : ICrashLogSender
    {
        #region Nested Types

        [Serializable]
        private sealed class Payload
        {
            public string reportId;
            public string kind;
            public string reason;
            public string sessionId;
            public string startedAtUtc;
            public string detectedAtUtc;
            public string appVersion;
            public string unityVersion;
            public string platform;
            public string deviceModel;
            public string operatingSystem;
            public string log;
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

        #endregion

        #region Properties

        /// <summary>보낼 로그의 최대 바이트 수. 넘으면 끝부분만 보냅니다. 기본값 256KB.</summary>
        public int MaxLogBytes { get; set; } = 256 * 1024;

        /// <summary>보내기 전에 로그 문자열을 고치는 함수. 개인정보나 토큰을 지울 때 씁니다.</summary>
        public Func<string, string> Redactor { get; set; }

        #endregion

        #region Constructors

        /// <param name="client">보낼 때 쓸 네트워크 클라이언트.</param>
        /// <param name="path">보고서 업로드 엔드포인트 경로. 예: "/diagnostics/crash"</param>
        /// <param name="requiresAuth">엔드포인트에 인증이 필요한지. 기본값은 false 입니다.</param>
        public NetworkCrashLogSender(INetworkClient client, string path, bool requiresAuth = false)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _path = string.IsNullOrEmpty(path) ? throw new ArgumentException("경로가 비어 있습니다.", nameof(path)) : path;
            _requiresAuth = requiresAuth;
        }

        #endregion

        #region Public API

        public void Send(CrashReport report, Action<bool> onCompleted)
        {
            SendAsync(report, onCompleted).Forget();
        }

        #endregion

        #region Private Helpers

        private async UniTaskVoid SendAsync(CrashReport report, Action<bool> onCompleted)
        {
            bool isSuccess = false;

            try
            {
                if (!report.TryReadLogTail(MaxLogBytes, out string log))
                {
                    log = string.Empty;
                }

                if (Redactor != null)
                {
                    log = Redactor(log) ?? string.Empty;
                }

                Payload payload = new Payload
                {
                    reportId = report.ReportId,
                    kind = report.Kind.ToString(),
                    reason = report.Reason,
                    sessionId = report.SessionId,
                    startedAtUtc = report.StartedAtUtc.ToString("o"),
                    detectedAtUtc = report.DetectedAtUtc.ToString("o"),
                    appVersion = report.AppVersion,
                    unityVersion = report.UnityVersion,
                    platform = report.Platform,
                    deviceModel = report.DeviceModel,
                    operatingSystem = report.OperatingSystem,
                    log = log
                };

                NetworkRequest request = NetworkRequest.Post(_path, payload, _requiresAuth);
                NetworkResult<EmptyResponse> result = await _client.SendAsync<EmptyResponse>(request);
                isSuccess = result.IsSuccess;
            }
            catch (Exception exception)
            {
                Log.Error($"[NetworkCrashLogSender] 보고서 {report.ReportId} 전송 중 예외 발생.\n{exception}", LogColor.Red);
            }

            onCompleted?.Invoke(isSuccess);
        }

        #endregion
    }
}
