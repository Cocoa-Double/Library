namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 앱이 포그라운드일 때 받은 푸시를 로컬 알림으로 띄우는 계약입니다.
    /// </summary>
    /// <remarks>
    /// 백그라운드 알림은 OS 가 직접 표시하므로 이 계약은 포그라운드에서만 쓰입니다.
    /// data payload 는 알림에 싣지 않고 PushManager.MessageReceived 로 전달됩니다.
    /// </remarks>
    public interface ILocalNotifier
    {
        /// <summary>알림 하나를 바로 표시합니다. 실패해도 예외를 던지지 않고 false 를 돌려줍니다.</summary>
        bool Show(string title, string body, string channelId = null);
    }
}
