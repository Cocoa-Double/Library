namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 토픽 구독과 해제의 결과입니다. SDK 별 예외를 드러내지 않고 값으로 알립니다.
    /// </summary>
    public enum TopicResult
    {
        //== 성공했습니다.
        Ok,

        //== 토픽 이름이 형식에 맞지 않습니다.
        InvalidTopic,

        //== PushManager 나 공급자가 초기화되지 않았습니다.
        NotInitialized,

        //== SDK 가 실패를 알렸습니다. 원인은 로그에 남습니다.
        ProviderError
    }
}
