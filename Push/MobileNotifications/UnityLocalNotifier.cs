using System;
#if UNITY_ANDROID
using System.Collections.Generic;
using Unity.Notifications.Android;
#endif
#if UNITY_IOS
using Unity.Notifications.iOS;
#endif

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Push
{
    /// <summary>
    /// Unity Mobile Notifications 로 로컬 알림을 띄우는 ILocalNotifier 구현입니다.
    /// </summary>
    /// <remarks>
    /// 포그라운드에서 받은 푸시를 알림처럼 보여줄 때만 씁니다. 백그라운드 알림은 OS 가 직접 표시합니다.
    /// Android 는 채널을 처음 쓸 때 등록하고, iOS 는 1초 뒤 한 번 울리는 트리거로 바로 표시합니다.
    /// 에디터와 PC 에서는 알림 대신 로그를 남기고 false 를 돌려줍니다.
    /// </remarks>
    public sealed class UnityLocalNotifier : ILocalNotifier
    {
        #region Constants

        private const string DefaultChannelId = "default";

        #endregion

        #region Fields

#if UNITY_ANDROID
        private readonly string _channelName;
        private readonly string _channelDescription;

        //== 같은 ID 로 다시 등록해도 문제는 없지만 호출 비용을 아끼려고 기억해 둡니다.
        private readonly HashSet<string> _registeredChannels = new HashSet<string>();
#endif

        #endregion

        #region Constructors

        /// <param name="channelName">Android 설정 화면에 보이는 채널 이름. 다른 플랫폼에서는 쓰지 않습니다.</param>
        /// <param name="channelDescription">Android 설정 화면에 보이는 채널 설명. 다른 플랫폼에서는 쓰지 않습니다.</param>
        public UnityLocalNotifier(string channelName = "Notifications", string channelDescription = "Push notifications")
        {
#if UNITY_ANDROID
            _channelName = string.IsNullOrEmpty(channelName) ? "Notifications" : channelName;
            _channelDescription = channelDescription ?? string.Empty;
#endif
        }

        #endregion

        #region Public API - ILocalNotifier

        public bool Show(string title, string body, string channelId = null)
        {
            string id = string.IsNullOrEmpty(channelId) ? DefaultChannelId : channelId;

            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                ShowAndroid(id, title, body);
                return true;
#elif UNITY_IOS && !UNITY_EDITOR
                ShowIos(id, title, body);
                return true;
#else
                Log.Info($"[UnityLocalNotifier] 이 플랫폼에서는 알림을 띄우지 않습니다: {title} / {body}");
                return false;
#endif
            }
            catch (Exception e)
            {
                Log.Error($"[UnityLocalNotifier] 알림 표시 실패: {e}", LogColor.Red);
                return false;
            }
        }

        #endregion

        #region Private Helpers - Android

#if UNITY_ANDROID
        private void ShowAndroid(string channelId, string title, string body)
        {
            EnsureAndroidChannel(channelId);

            //== 아이콘을 지정하지 않으면 앱 기본 아이콘을 씁니다.
            AndroidNotification notification = new AndroidNotification
            {
                Title = title ?? string.Empty,
                Text = body ?? string.Empty,
                FireTime = DateTime.Now
            };

            AndroidNotificationCenter.SendNotification(notification, channelId);
        }

        private void EnsureAndroidChannel(string channelId)
        {
            if (_registeredChannels.Contains(channelId))
            {
                return;
            }

            AndroidNotificationCenter.RegisterNotificationChannel(new AndroidNotificationChannel
            {
                Id = channelId,
                Name = _channelName,
                Description = _channelDescription,
                Importance = Importance.Default
            });

            //== 등록이 끝난 뒤에 기억합니다. 등록이 실패한 채널은 다음 Show 에서 다시 시도합니다.
            _registeredChannels.Add(channelId);
        }
#endif

        #endregion

        #region Private Helpers - iOS

#if UNITY_IOS
        private void ShowIos(string channelId, string title, string body)
        {
            //== ThreadIdentifier 로 같은 채널의 알림을 묶습니다.
            iOSNotification notification = new iOSNotification
            {
                Identifier = Guid.NewGuid().ToString("N"),
                Title = title ?? string.Empty,
                Body = body ?? string.Empty,
                ThreadIdentifier = channelId,
                ShowInForeground = true,
                ForegroundPresentationOption = PresentationOption.Alert | PresentationOption.Sound,
                Trigger = new iOSNotificationTimeIntervalTrigger
                {
                    TimeInterval = TimeSpan.FromSeconds(1),
                    Repeats = false
                }
            };

            iOSNotificationCenter.ScheduleNotification(notification);
        }
#endif

        #endregion
    }
}
