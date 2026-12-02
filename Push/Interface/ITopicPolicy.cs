namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 포그라운드에서 받은 메시지를 로컬 알림으로 띄울지 토픽별로 정하는 정책입니다.
    /// </summary>
    /// <remarks>
    /// PushManager 는 메시지가 오면 이 정책으로 ForegroundAction 을 구해, ShowLocal 이면 ILocalNotifier 로 띄우고 Suppress 면 이벤트만 발생시킵니다.
    /// 정책을 넘기지 않으면 모두 Suppress 입니다.
    /// </remarks>
    public interface ITopicPolicy
    {
        /// <summary>메시지를 어떻게 다룰지 정합니다.</summary>
        ForegroundAction Decide(PushMessage message);
    }
}
