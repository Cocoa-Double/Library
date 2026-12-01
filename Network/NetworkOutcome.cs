namespace Cocoa.Lib.Network
{
    /// <summary>
    /// NetworkStatus 를 호출하는 쪽이 다루기 쉬운 세 갈래로 묶은 분류입니다.
    /// </summary>
    public enum NetworkOutcome
    {
        //== 성공 (2xx).
        Success,

        //== 실패. 통신은 정상이었고 서버가 요청을 거부했습니다 (HttpError, Unauthorized, Suspended). 보통 화면이나 흐름에서 처리합니다.
        Failure,

        //== 에러. 서버 응답을 제대로 받지 못했습니다 (오프라인, 타임아웃, 연결 오류, 서버 오류, 직렬화, 취소). 보통 재시도나 재접속 안내로 처리합니다.
        Error
    }
}
