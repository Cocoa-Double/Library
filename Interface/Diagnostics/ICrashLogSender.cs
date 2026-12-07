using System;

namespace Cocoa.Lib.Diagnostics
{
    /// <summary>
    /// 비정상 종료 보고서를 어딘가로 보내는 계약입니다. CrashReporter 가 동의를 받은 뒤 보고서마다 부릅니다.
    /// </summary>
    /// <remarks>
    /// 기본 구현은 CocoaLib.Diagnostics.Network 어셈블리의 NetworkCrashLogSender 입니다(INetworkClient 로 POST).
    /// Firebase Storage, 메신저 웹훅처럼 다른 곳으로 보내려면 이 계약을 직접 구현하세요.
    /// onCompleted 는 메인 스레드에서 정확히 한 번 불러야 합니다. true 면 CrashReporter 가 보고서를 지우고, false 면 남겨 두었다가 다음에 다시 보냅니다.
    /// </remarks>
    public interface ICrashLogSender
    {
        /// <summary>보고서를 보냅니다. 끝나면 성공 여부로 onCompleted 를 부릅니다.</summary>
        void Send(CrashReport report, Action<bool> onCompleted);
    }
}
