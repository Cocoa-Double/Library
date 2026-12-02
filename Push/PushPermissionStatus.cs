namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 알림 권한 상태입니다. iOS 와 Android 의 권한 응답을 하나로 모읍니다.
    /// </summary>
    public enum PushPermissionStatus
    {
        //== 아직 묻지 않았습니다.
        NotDetermined,

        //== 허용됐습니다.
        Granted,

        //== 거부됐습니다.
        Denied,

        //== 요청은 끝났지만 SDK 가 결과를 알려주지 않습니다. 정확한 상태가 필요하면 플랫폼 권한 API 로 확인하세요.
        Unknown
    }
}
