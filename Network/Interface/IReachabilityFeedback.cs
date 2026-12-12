namespace Cocoa.Lib.Network
{
    /// <summary>
    /// 실제 요청의 결과를 도달성 모니터에 알려 주는 선택 계약입니다. IReachabilityMonitor 구현이 함께 구현하면 NetworkClient 가 부릅니다.
    /// </summary>
    /// <remarks>
    /// NetworkClient 는 요청 전에 매번 확인 요청을 보내지 않고 바로 보냅니다. 서버에서 응답이 왔다면 온라인이 확실하므로,
    /// 모니터가 그 사실을 캐시해 두면 연결 오류가 났을 때만 확인 요청을 보내게 됩니다.
    /// 구현하지 않은 모니터도 그대로 동작합니다. 이 경우 연결 오류가 날 때마다 CheckAsync 의 캐시 정책대로 확인합니다.
    /// </remarks>
    public interface IReachabilityFeedback
    {
        /// <summary>서버에서 응답(HTTP 오류 포함)을 받았습니다. 온라인으로 보고 확인 시각을 새로 고칩니다. 메인 스레드에서 부릅니다.</summary>
        void ReportReachable();
    }
}
