namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 앱이 포그라운드일 때 받은 메시지를 어떻게 다룰지에 대한 결정입니다. ITopicPolicy 가 정합니다.
    /// </summary>
    public enum ForegroundAction
    {
        //== 로컬 알림으로 띄웁니다. ILocalNotifier 가 없으면 띄우지 않습니다.
        ShowLocal,

        //== 알림 없이 이벤트만 발생시킵니다.
        Suppress
    }
}
