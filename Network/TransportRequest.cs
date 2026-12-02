using System.Collections.Generic;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 전송 계층에 넘기는 완성된 요청입니다. 절대 URL, 직렬화된 본문, 모든 헤더가 채워져 있습니다.
    /// </summary>
    public sealed class TransportRequest
    {
        #region Properties

        /// <summary>HTTP 메서드.</summary>
        public HttpVerb Verb { get; set; }

        /// <summary>BaseUrl 과 경로를 합친 절대 URL.</summary>
        public string Url { get; set; }

        /// <summary>UTF-8 본문. 없으면 null.</summary>
        public byte[] Body { get; set; }

        /// <summary>타임아웃(초). 0 이면 전송 구현의 기본값을 씁니다.</summary>
        public int TimeoutSeconds { get; set; }

        /// <summary>요청 헤더. 앞에서부터 차례로 적용하므로 같은 이름이면 뒤의 값이 남습니다.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Headers { get; set; }

        #endregion
    }
}
