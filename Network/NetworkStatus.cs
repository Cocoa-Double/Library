namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 네트워크 요청의 최종 분류입니다. 전송 결과와 HTTP 응답 코드를 호출하는 쪽이 분기하기 쉬운 하나의 값으로 모읍니다.
    /// </summary>
    public enum NetworkStatus
    {
        //== 요청 성공 (HTTP 2xx).
        Success = 0,

        //== 기기가 오프라인이거나 도달성 확인에 실패했습니다. 재시도 대상입니다.
        Offline,

        //== 요청 시간 초과. 재시도 대상입니다.
        Timeout,

        //== 연결 실패나 데이터 처리 오류. 일시적인 문제로 보고 재시도합니다.
        ConnectionError,

        //== 서버 오류 (HTTP 5xx). 일시적인 문제로 보고 재시도합니다.
        ServerUnavailable,

        //== 인증 만료 또는 실패 (HTTP 401). 토큰을 갱신한 뒤 한 번 다시 보냅니다.
        Unauthorized,

        //== 계정 정지. NetworkClientConfig.ClassifyHttpError 가 판정합니다. 영구 실패입니다.
        Suspended,

        //== 그 외 HTTP 오류 (대부분 4xx). 영구 실패입니다.
        HttpError,

        //== 요청 본문 직렬화 또는 응답 본문 역직렬화 실패.
        SerializationError,

        //== CancellationToken 으로 취소됐습니다.
        Canceled
    }
}
