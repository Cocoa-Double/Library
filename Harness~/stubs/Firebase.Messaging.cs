// Firebase Unity SDK(Firebase.App + Firebase.Messaging) 시그니처 스텁. 하네스 컴파일 전용 — 동작 없음.
// 실제 SDK 는 Google 레지스트리로만 배포되어 하네스 환경에서 받을 수 없다. CocoaLib 이 쓰는 표면만 실제 시그니처대로 옮겼다.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Firebase
{
    public enum DependencyStatus { Available, UnavailableDisabled, UnavailableInvalid, UnavilableMissing, UnavailablePermission, UnavailableUpdaterequired, UnavailableUpdating, UnavailableOther }

    public sealed class FirebaseApp : IDisposable
    {
        public static FirebaseApp DefaultInstance => null;
        public static Task<DependencyStatus> CheckAndFixDependenciesAsync() => Task.FromResult(DependencyStatus.Available);
        public static Task<DependencyStatus> CheckDependenciesAsync() => Task.FromResult(DependencyStatus.Available);
        public void Dispose() { }
    }
}

namespace Firebase.Messaging
{
    public sealed class FirebaseNotification
    {
        public string Title { get; }
        public string Body { get; }
        public string Icon { get; }
        public string Sound { get; }
        public string ClickAction { get; }
    }

    public sealed class FirebaseMessage
    {
        public string From { get; }
        public string To { get; }
        public string MessageId { get; }
        public string MessageType { get; }
        public string CollapseKey { get; }
        public IDictionary<string, string> Data { get; }
        public byte[] RawData { get; }
        public string Error { get; }
        public string ErrorDescription { get; }
        public FirebaseNotification Notification { get; }
        public bool NotificationOpened { get; }
        public string Link { get; }
        public TimeSpan TimeToLive { get; }
        public string Priority { get; }
    }

    public sealed class MessageReceivedEventArgs : EventArgs
    {
        public MessageReceivedEventArgs(FirebaseMessage msg) { Message = msg; }
        public FirebaseMessage Message { get; set; }
    }

    public sealed class TokenReceivedEventArgs : EventArgs
    {
        public TokenReceivedEventArgs(string token) { Token = token; }
        public string Token { get; set; }
    }

    public static class FirebaseMessaging
    {
        public static event EventHandler<MessageReceivedEventArgs> MessageReceived { add { } remove { } }
        public static event EventHandler<TokenReceivedEventArgs> TokenReceived { add { } remove { } }
        public static bool TokenRegistrationOnInitEnabled { get; set; }
        public static Task SubscribeAsync(string topic) => Task.CompletedTask;
        public static Task UnsubscribeAsync(string topic) => Task.CompletedTask;
        public static Task RequestPermissionAsync() => Task.CompletedTask;
        public static Task<string> GetTokenAsync() => Task.FromResult(string.Empty);
        public static Task DeleteTokenAsync() => Task.CompletedTask;
    }
}
