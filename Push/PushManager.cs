using System;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// 푸시 시스템의 진입점입니다. 공급자, 로컬 알림, 토큰 전송, 토픽 정책을 조립하고 토큰, 메시지, 알림 열기 이벤트를 게임에 노출합니다.
    /// </summary>
    /// <remarks>
    /// 보통 Default 를 쓰고, 테스트처럼 분리가 필요하면 직접 만듭니다. 공급자의 이벤트는 메인 스레드에서 온다고 가정합니다.
    /// <para>
    /// 이벤트 구독은 InitializeAsync 보다 먼저 하세요. 꺼진 앱을 알림으로 실행하면 SDK 가 초기화 도중에 그 메시지를 보냅니다.
    /// 그 시점에 NotificationOpened 구독자가 없으면 메시지를 보관해 두므로, 나중에 TryConsumeOpenedMessage 로 꺼낼 수 있습니다.
    /// </para>
    /// <para>
    /// 구독자, 정책, 로컬 알림에서 난 예외는 잡아서 로그로 남깁니다. 한 구독자의 예외가 다른 구독자나 처리를 막지 않습니다.
    /// </para>
    /// </remarks>
    public sealed class PushManager
    {
        #region Nested Types

        /// <summary>PushManager 조립 설정입니다. Provider 만 필수입니다.</summary>
        public sealed class Config
        {
            //== 설정 객체라 auto-property 로 둡니다.

            /// <summary>필수. 푸시 SDK 어댑터. 예: FirebaseMessagingProvider</summary>
            public IPushProvider Provider { get; set; }

            /// <summary>선택. 포그라운드 로컬 알림. null 이면 ShowLocal 결정이 와도 띄우지 않습니다.</summary>
            public ILocalNotifier LocalNotifier { get; set; }

            /// <summary>선택. 토큰 자동 전송. null 이면 TokenChanged 이벤트만 발생합니다.</summary>
            public IPushTokenSink TokenSink { get; set; }

            /// <summary>선택. 토픽별 포그라운드 정책. null 이면 모두 Suppress 입니다.</summary>
            public ITopicPolicy TopicPolicy { get; set; }

            /// <summary>로컬 알림 채널 ID. Android 8 이상에서 필요하고 iOS 에서는 묶음 ID 로 씁니다.</summary>
            public string LocalChannelId { get; set; } = "default";
        }

        #endregion

        #region Static

        private static PushManager _default;

        /// <summary>공용 인스턴스. 첫 접근 때 초기화되지 않은 상태로 만들어집니다.</summary>
        public static PushManager Default
        {
            get { return _default ?? (_default = new PushManager()); }
        }

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 초기화 상태가 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _default?.Shutdown();
            _default = null;
        }

        #endregion

        #region Fields

        private Config _config;
        private bool _isInitialized;
        private string _currentToken = string.Empty;

        //== 진행 중인 초기화. 동시에 들어온 호출은 같은 결과를 함께 기다립니다.
        private UniTaskCompletionSource<bool> _initializeSource;

        //== NotificationOpened 구독자가 없을 때 도착한, 알림으로 열린 메시지.
        private bool _hasPendingOpened;
        private PushMessage _pendingOpened;

        #endregion

        #region Events

        /// <summary>등록 토큰을 받으면 발생합니다. 첫 등록과 이후 토큰 변경 모두 해당합니다.</summary>
        public event Action<string> TokenChanged;

        /// <summary>앱이 실행 중일 때 메시지를 받으면 발생합니다. 로컬 알림은 정책에 따라 별도로 띄웁니다.</summary>
        public event Action<PushMessage> MessageReceived;

        /// <summary>사용자가 알림을 눌러 들어오면 발생합니다. data payload 로 화면을 이동할 때 씁니다.</summary>
        public event Action<PushMessage> NotificationOpened;

        #endregion

        #region Properties

        /// <summary>초기화가 성공했는지.</summary>
        public bool IsInitialized
        {
            get { return _isInitialized; }
        }

        /// <summary>마지막으로 받은 토큰. 아직 없으면 빈 문자열입니다. 늦게 구독한 쪽도 바로 읽을 수 있습니다.</summary>
        public string CurrentToken
        {
            get { return _currentToken; }
        }

        #endregion

        #region Lifecycle

        /// <summary>
        /// 설정으로 공급자를 초기화합니다. 이미 초기화 중이면 그 결과를 함께 기다립니다.
        /// </summary>
        /// <returns>푸시를 받을 수 있는 상태가 되면 true. 실패하면 다시 호출할 수 있습니다.</returns>
        public UniTask<bool> InitializeAsync(Config config)
        {
            if (config == null || config.Provider == null)
            {
                throw new ArgumentException("Config.Provider 가 필요합니다.", nameof(config));
            }

            if (_isInitialized)
            {
                WarnIfDifferent(config);
                return UniTask.FromResult(true);
            }

            if (_initializeSource != null)
            {
                WarnIfDifferent(config);
                return _initializeSource.Task;
            }

            //== 초기화가 동기로 끝나면 필드가 이미 비었을 수 있으므로 지역 변수로 돌려줍니다.
            UniTaskCompletionSource<bool> source = new UniTaskCompletionSource<bool>();
            _initializeSource = source;
            _config = config;
            RunInitializeAsync(config, source).Forget();
            return source.Task;
        }

        /// <summary>
        /// 공급자 이벤트 구독을 끊고 초기화 전 상태로 돌립니다. 공급자가 IDisposable 이면 함께 정리합니다.
        /// </summary>
        public void Shutdown()
        {
            Config config = _config;
            if (config == null)
            {
                return;
            }

            Unsubscribe(config.Provider);
            (config.Provider as IDisposable)?.Dispose();

            _config = null;
            _isInitialized = false;
            _initializeSource = null;
            _hasPendingOpened = false;
            _pendingOpened = default;
        }

        #endregion

        #region Public API - Permission

        /// <summary>OS 알림 권한을 요청합니다.</summary>
        /// <exception cref="InvalidOperationException">초기화가 성공하기 전에 호출했을 때.</exception>
        public UniTask<PushPermissionStatus> RequestPermissionAsync()
        {
            if (!_isInitialized)
            {
                throw new InvalidOperationException("PushManager.InitializeAsync 가 먼저 성공해야 합니다.");
            }

            return _config.Provider.RequestPermissionAsync();
        }

        #endregion

        #region Public API - Topic

        /// <summary>토픽을 구독합니다. 초기화 전이면 NotInitialized 를 돌려줍니다.</summary>
        public UniTask<TopicResult> SubscribeAsync(string topic)
        {
            return _isInitialized
                ? _config.Provider.SubscribeAsync(topic)
                : UniTask.FromResult(TopicResult.NotInitialized);
        }

        /// <summary>토픽 구독을 해제합니다. 초기화 전이면 NotInitialized 를 돌려줍니다.</summary>
        public UniTask<TopicResult> UnsubscribeAsync(string topic)
        {
            return _isInitialized
                ? _config.Provider.UnsubscribeAsync(topic)
                : UniTask.FromResult(TopicResult.NotInitialized);
        }

        #endregion

        #region Public API - Token & Opened Message

        /// <summary>
        /// 현재 토큰을 TokenSink 로 다시 보냅니다. 로그인처럼 서버가 토큰을 받을 수 있게 된 시점에 부릅니다.
        /// 토큰이나 전송 구현이 없으면 아무 일도 하지 않습니다.
        /// </summary>
        public UniTask ResendTokenAsync()
        {
            IPushTokenSink sink = _config?.TokenSink;
            if (sink == null || string.IsNullOrEmpty(_currentToken))
            {
                return UniTask.CompletedTask;
            }

            return sink.SendAsync(_currentToken);
        }

        /// <summary>
        /// NotificationOpened 구독자가 없을 때 도착해 보관된 메시지를 꺼냅니다. 꺼내면 비워집니다.
        /// </summary>
        /// <returns>보관된 메시지가 있었으면 true.</returns>
        public bool TryConsumeOpenedMessage(out PushMessage message)
        {
            message = _pendingOpened;
            bool hasMessage = _hasPendingOpened;

            _hasPendingOpened = false;
            _pendingOpened = default;
            return hasMessage;
        }

        #endregion

        #region Private Helpers - Initialize

        private async UniTaskVoid RunInitializeAsync(Config config, UniTaskCompletionSource<bool> source)
        {
            //== 초기화 도중 SDK 가 바로 토큰이나 메시지를 보낼 수 있어 이벤트를 먼저 연결합니다.
            Subscribe(config.Provider);

            bool isReady = false;
            try
            {
                isReady = await config.Provider.InitializeAsync();
            }
            catch (Exception e)
            {
                Log.Error($"[PushManager] 공급자 초기화 중 예외 발생: {e}", LogColor.Red);
            }

            //== 기다리는 동안 Shutdown 이나 다른 초기화로 바뀌었으면 이 결과는 버립니다.
            if (_initializeSource != source)
            {
                source.TrySetResult(false);
                return;
            }

            _initializeSource = null;

            if (isReady)
            {
                _isInitialized = true;
            }
            else
            {
                //== 실패하면 연결을 되돌려, 다시 초기화할 때 이벤트가 두 번 연결되지 않게 합니다.
                Unsubscribe(config.Provider);
                _config = null;
            }

            source.TrySetResult(isReady);
        }

        private void WarnIfDifferent(Config config)
        {
            if (!ReferenceEquals(config, _config))
            {
                Log.Warning("[PushManager] 이미 다른 설정으로 초기화했거나 초기화 중이라 새 설정은 무시합니다.", LogColor.Yellow);
            }
        }

        #endregion

        #region Private Helpers - Provider Events

        private void Subscribe(IPushProvider provider)
        {
            provider.TokenReceived += OnProviderTokenReceived;
            provider.MessageReceived += OnProviderMessageReceived;
            provider.NotificationOpened += OnProviderNotificationOpened;
        }

        private void Unsubscribe(IPushProvider provider)
        {
            provider.TokenReceived -= OnProviderTokenReceived;
            provider.MessageReceived -= OnProviderMessageReceived;
            provider.NotificationOpened -= OnProviderNotificationOpened;
        }

        private void OnProviderTokenReceived(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            _currentToken = token;

            //== 구독자 이벤트는 전송 결과와 상관없이 항상 발생시킵니다.
            Raise(TokenChanged, token, nameof(TokenChanged));

            IPushTokenSink sink = _config?.TokenSink;
            if (sink != null)
            {
                SendTokenAsync(sink, token).Forget();
            }
        }

        //== 전송 실패는 로그만 남깁니다. 재시도는 전송 구현의 정책입니다.
        private static async UniTaskVoid SendTokenAsync(IPushTokenSink sink, string token)
        {
            try
            {
                await sink.SendAsync(token);
            }
            catch (Exception e)
            {
                Log.Error($"[PushManager] 토큰 전송 실패: {e}", LogColor.Red);
            }
        }

        //== 정책으로 로컬 알림을 띄울지 정한 뒤 MessageReceived 를 발생시킵니다.
        private void OnProviderMessageReceived(PushMessage message)
        {
            Config config = _config;
            if (config != null && ShouldShowLocal(config, message))
            {
                try
                {
                    config.LocalNotifier.Show(message.Title, message.Body, config.LocalChannelId);
                }
                catch (Exception e)
                {
                    Log.Error($"[PushManager] 로컬 알림 표시 중 예외 발생: {e}", LogColor.Red);
                }
            }

            Raise(MessageReceived, message, nameof(MessageReceived));
        }

        private void OnProviderNotificationOpened(PushMessage message)
        {
            //== 구독자가 아직 없으면(보통 앱 실행 직후) 메시지를 보관해 딥링크를 잃지 않게 합니다.
            if (NotificationOpened == null)
            {
                _hasPendingOpened = true;
                _pendingOpened = message;
                return;
            }

            Raise(NotificationOpened, message, nameof(NotificationOpened));
        }

        //== 로컬 알림이 있고, 표시할 내용이 있고, 정책이 ShowLocal 일 때만 띄웁니다. 정책이 없거나 예외가 나면 띄우지 않습니다.
        private static bool ShouldShowLocal(Config config, PushMessage message)
        {
            if (config.LocalNotifier == null || config.TopicPolicy == null || !message.HasNotification)
            {
                return false;
            }

            try
            {
                return config.TopicPolicy.Decide(message) == ForegroundAction.ShowLocal;
            }
            catch (Exception e)
            {
                Log.Error($"[PushManager] 토픽 정책에서 예외 발생: {e}", LogColor.Red);
                return false;
            }
        }

        //== 구독자 하나의 예외가 나머지를 막지 않도록 개별로 호출합니다. 푸시 이벤트는 드물어 GetInvocationList 의 배열 할당은 문제되지 않습니다.
        private static void Raise<T>(Action<T> handlers, T arg, string eventName)
        {
            if (handlers == null)
            {
                return;
            }

            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<T>)list[i]).Invoke(arg);
                }
                catch (Exception e)
                {
                    Log.Error($"[PushManager] {eventName} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion
    }
}
