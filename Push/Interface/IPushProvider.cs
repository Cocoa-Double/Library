using System;

using Cysharp.Threading.Tasks;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 푸시 SDK 를 감싸는 계약입니다. PushManager 가 Firebase Messaging 같은 SDK 를 직접 참조하지 않도록 어댑터를 끼웁니다.
    /// </summary>
    /// <remarks>
    /// 구현은 SDK 초기화와 이벤트 구독을 맡고, 토큰과 메시지를 이벤트로 올려 보냅니다.
    /// 이벤트는 메인 스레드에서 발생시켜야 합니다. 토픽 결과는 SDK 예외 대신 TopicResult 로 돌려줍니다.
    /// </remarks>
    public interface IPushProvider
    {
        /// <summary>등록 토큰을 받으면 발생합니다. 토큰이 바뀔 때도 발생합니다.</summary>
        event Action<string> TokenReceived;

        /// <summary>앱이 실행 중일 때 메시지를 받으면 발생합니다.</summary>
        event Action<PushMessage> MessageReceived;

        /// <summary>사용자가 알림을 눌러 앱에 들어오면 발생합니다.</summary>
        event Action<PushMessage> NotificationOpened;

        /// <summary>SDK 를 초기화합니다. 푸시를 받을 수 있는 상태가 되면 true.</summary>
        UniTask<bool> InitializeAsync();

        /// <summary>OS 알림 권한을 요청합니다.</summary>
        UniTask<PushPermissionStatus> RequestPermissionAsync();

        /// <summary>토픽을 구독합니다.</summary>
        UniTask<TopicResult> SubscribeAsync(string topic);

        /// <summary>토픽 구독을 해제합니다.</summary>
        UniTask<TopicResult> UnsubscribeAsync(string topic);
    }
}
