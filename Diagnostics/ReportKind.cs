namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 보고서가 만들어진 까닭입니다.
    /// </summary>
    public enum ReportKind
    {
        /// <summary>직전 실행이 비정상 종료됐습니다. 다음 실행에서 자동으로 만들어집니다.</summary>
        Crash = 0,

        /// <summary>게임 코드나 플레이어가 문제를 직접 보고했습니다. 예: 캐릭터가 10초 넘게 멈춤, 문의 화면의 "로그 보내기".</summary>
        Issue = 1,

        /// <summary>메인 스레드가 정해 둔 시간 넘게 응답하지 않다가 회복했습니다.</summary>
        Hang = 2,
    }
}
