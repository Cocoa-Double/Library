using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// NetworkClient 설정입니다. 서버 주소, 공통 헤더, 기본 타임아웃과 재시도 정책을 한곳에 모읍니다.
    /// </summary>
    /// <remarks>
    /// NetworkClient 는 요청마다 이 객체를 읽으므로, 만든 뒤에 값을 바꾸면 다음 요청부터 반영됩니다.
    /// </remarks>
    public sealed class NetworkClientConfig
    {
        #region Properties

        //== 설정 객체라 auto-property 로 둡니다.

        /// <summary>서버 기본 URL. 예: "https://api.example.com"</summary>
        public string BaseUrl { get; set; }

        /// <summary>x-client-build 헤더 값. 보통 Application.version 을 넣습니다. 비어 있으면 헤더를 붙이지 않습니다.</summary>
        public string ClientBuildVersion { get; set; }

        /// <summary>요청의 기본 타임아웃(초).</summary>
        public int DefaultTimeoutSeconds { get; set; } = 15;

        /// <summary>요청에 정책이 없을 때 쓰는 재시도 정책.</summary>
        public RetryPolicy DefaultRetry { get; set; } = RetryPolicy.Default;

        /// <summary>모든 요청에 붙는 공통 헤더.</summary>
        public List<KeyValuePair<string, string>> DefaultHeaders { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// HTTP 4xx 응답을 서버의 에러 형식에 맞게 다시 분류하는 훅입니다. (응답 코드, 본문, 기본 분류) 를 받아 최종 NetworkStatus 를 돌려줍니다.
        /// </summary>
        /// <remarks>
        /// 기본 분류는 401 이면 Unauthorized, 나머지 4xx 는 HttpError 입니다. 바꿀 필요가 없는 응답은 기본 분류를 그대로 돌려주세요.
        /// 라이브러리는 서버의 에러 DTO 를 모르므로, 예를 들어 401 이면서 본문에 정지 사유가 있으면 Suspended 를 돌려주는 판정을 앱이 넣습니다.
        /// <code>
        /// config.ClassifyHttpError = (code, body, status) =&gt; code == 401 &amp;&amp; IsSuspended(body) ? NetworkStatus.Suspended : status;
        /// </code>
        /// Suspended 는 정지 처리, Unauthorized 는 토큰 갱신 후 재시도, 재시도 대상 상태는 재시도, 그 밖의 상태는 그대로 실패로 처리합니다.
        /// Unauthorized 를 돌려주면 그 요청을 다시 보내므로, 두 번 처리되면 안 되는 요청이 섞이지 않도록 조건을 좁게 잡으세요.
        /// </remarks>
        public Func<long, string, NetworkStatus, NetworkStatus> ClassifyHttpError { get; set; }

        #endregion
    }
}
