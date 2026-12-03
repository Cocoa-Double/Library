using System;
using System.Collections.Generic;

using Firebase;
using Firebase.Messaging;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// Firebase Cloud Messaging Unity SDK 를 IPushProvider 로 감싸는 어댑터입니다. PushManager 와 SDK 사이의 유일한 변환 지점입니다.
    /// </summary>
    /// <remarks>
    /// InitializeAsync 에서 의존성 확인(CheckAndFixDependenciesAsync)을 먼저 하고, 쓸 수 있을 때만 SDK 이벤트를 구독합니다.
    /// Firebase 의 Task 는 UniTask 로 바꿔 기다리므로 이어지는 코드는 메인 스레드에서 실행됩니다.
    /// SDK 이벤트가 다른 스레드에서 오면 메인 스레드로 넘긴 뒤에 올려 보냅니다.
    /// 알림을 눌러 들어온 메시지는 FirebaseMessage.NotificationOpened 로 구분해 NotificationOpened 로 올려 보냅니다.
    /// <para>FirebaseMessaging 의 이벤트는 정적이므로, 다 쓴 공급자는 Dispose 해서 구독을 끊으세요. PushManager.Shutdown 이 함께 처리합니다.</para>
    /// </remarks>
    public sealed class FirebaseMessagingProvider : IPushProvider, IDisposable
    {
        #region Fields

        private bool _isSubscribed;

        #endregion

        #region Events

        public event Action<string> TokenReceived;
        public event Action<PushMessage> MessageReceived;
        public event Action<PushMessage> NotificationOpened;

        #endregion

        #region Public API - IPushProvider

        public async UniTask<bool> InitializeAsync()
        {
            //== Google Play services 같은 의존성을 확인하고 고칩니다. 실패하면 토큰도 메시지도 오지 않습니다.
            DependencyStatus status = await FirebaseApp.CheckAndFixDependenciesAsync().AsUniTask();
            if (status != DependencyStatus.Available)
            {
                Log.Error($"[FirebaseMessagingProvider] Firebase 의존성을 해결하지 못했습니다: {status}", LogColor.Red);
                return false;
            }

            if (!_isSubscribed)
            {
                FirebaseMessaging.TokenReceived += OnFirebaseTokenReceived;
                FirebaseMessaging.MessageReceived += OnFirebaseMessageReceived;
                _isSubscribed = true;
            }

            return true;
        }

        /// <remarks>
        /// Firebase 는 권한 요청의 결과를 돌려주지 않으므로, 요청이 끝나면 Unknown 을 돌려줍니다.
        /// 허용 여부가 필요하면 플랫폼 권한 API(Android 13 이상의 POST_NOTIFICATIONS, iOS 의 알림 설정)로 확인하세요.
        /// </remarks>
        public async UniTask<PushPermissionStatus> RequestPermissionAsync()
        {
            try
            {
                await FirebaseMessaging.RequestPermissionAsync().AsUniTask();
                return PushPermissionStatus.Unknown;
            }
            catch (Exception e)
            {
                //== 예외는 사용자의 거부가 아니므로 Denied 가 아니라 Unknown 입니다.
                Log.Warning($"[FirebaseMessagingProvider] 권한 요청 중 예외 발생: {e.Message}", LogColor.Yellow);
                return PushPermissionStatus.Unknown;
            }
        }

        public UniTask<TopicResult> SubscribeAsync(string topic)
        {
            return RunTopicAsync(topic, true);
        }

        public UniTask<TopicResult> UnsubscribeAsync(string topic)
        {
            return RunTopicAsync(topic, false);
        }

        #endregion

        #region Public API - Lifecycle

        /// <summary>FirebaseMessaging 정적 이벤트 구독을 끊습니다. 다시 InitializeAsync 하면 다시 구독합니다.</summary>
        public void Dispose()
        {
            if (!_isSubscribed)
            {
                return;
            }

            FirebaseMessaging.TokenReceived -= OnFirebaseTokenReceived;
            FirebaseMessaging.MessageReceived -= OnFirebaseMessageReceived;
            _isSubscribed = false;
        }

        #endregion

        #region Private Helpers - Topic

        private async UniTask<TopicResult> RunTopicAsync(string topic, bool subscribe)
        {
            if (!IsValidTopic(topic))
            {
                return TopicResult.InvalidTopic;
            }

            if (!_isSubscribed)
            {
                return TopicResult.NotInitialized;
            }

            try
            {
                if (subscribe)
                {
                    await FirebaseMessaging.SubscribeAsync(topic).AsUniTask();
                }
                else
                {
                    await FirebaseMessaging.UnsubscribeAsync(topic).AsUniTask();
                }

                return TopicResult.Ok;
            }
            catch (Exception e)
            {
                string action = subscribe ? "구독" : "구독 해제";
                Log.Error($"[FirebaseMessagingProvider] '{topic}' {action} 실패: {e.Message}", LogColor.Red);
                return TopicResult.ProviderError;
            }
        }

        //== FCM 토픽 이름 규칙은 [a-zA-Z0-9-_.~%]+ 입니다. 길이 제한은 SDK 가 검사합니다.
        private static bool IsValidTopic(string topic)
        {
            if (string.IsNullOrEmpty(topic))
            {
                return false;
            }

            for (int i = 0; i < topic.Length; i++)
            {
                char c = topic[i];
                bool isValid = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '-' || c == '_' || c == '.' || c == '~' || c == '%';

                if (!isValid)
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region Private Helpers - SDK Events

        private void OnFirebaseTokenReceived(object sender, TokenReceivedEventArgs e)
        {
            string token = e?.Token;
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            RunOnMainThread(() => TokenReceived?.Invoke(token));
        }

        private void OnFirebaseMessageReceived(object sender, MessageReceivedEventArgs e)
        {
            FirebaseMessage message = e?.Message;
            if (message == null)
            {
                return;
            }

            FirebaseNotification notification = message.Notification;

            //== SDK 의 Data 를 그대로 노출하지 않고 복사해, 이후 SDK 가 내용을 바꿔도 메시지가 변하지 않게 합니다.
            IReadOnlyDictionary<string, string> data = message.Data != null
                ? new Dictionary<string, string>(message.Data)
                : null;

            PushMessage pushMessage = new PushMessage(
                message.MessageId,
                message.From,
                notification?.Title,
                notification?.Body,
                data);

            //== 알림 트레이에서 눌러 들어온 메시지는 표시용이 아니라 화면 이동용입니다.
            bool isOpened = message.NotificationOpened;
            RunOnMainThread(() =>
            {
                if (isOpened)
                {
                    NotificationOpened?.Invoke(pushMessage);
                }
                else
                {
                    MessageReceived?.Invoke(pushMessage);
                }
            });
        }

        //== SDK 버전에 따라 이벤트가 다른 스레드에서 올 수 있다는 보고가 있어, 메인 스레드가 아니면 넘긴 뒤에 실행합니다.
        private static void RunOnMainThread(Action action)
        {
            if (PlayerLoopHelper.IsMainThread)
            {
                action();
            }
            else
            {
                UniTask.Post(action);
            }
        }

        #endregion
    }
}
