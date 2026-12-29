using UnityEngine;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 씬 전환에도 남는(DontDestroyOnLoad) 숨은 호스트 GameObject 를 만들고 컴포넌트를 붙이는 도우미입니다.
    /// 라이브러리의 공용 인스턴스(Default)와 드라이버가 같은 방식으로 호스트를 만들게 합니다.
    /// </summary>
    /// <remarks>
    /// 메인 스레드, 플레이 중에만 부르세요(DontDestroyOnLoad 는 에디트 모드에서 쓸 수 없습니다).
    /// AddComponent 가 Awake 를 동기로 부르므로, 돌려받기 전에 컴포넌트의 Awake 가 이미 끝나 있습니다.
    /// </remarks>
    public static class PersistentHost
    {
        #region Constants

        /// <summary>호스트 이름 머리. 하이어라키에서 라이브러리가 만든 오브젝트를 알아보게 합니다.</summary>
        public const string NamePrefix = "[Cocoa.Lib] ";

        #endregion

        #region Public API

        /// <summary>name 으로 호스트 GameObject 를 만들어 DontDestroyOnLoad 로 두고 T 를 붙여 돌려줍니다.</summary>
        public static T Create<T>(string name, HideFlags hideFlags = HideFlags.None) where T : Component
        {
            GameObject host = new GameObject(name);
            if (hideFlags != HideFlags.None)
            {
                host.hideFlags = hideFlags;
            }

            Object.DontDestroyOnLoad(host);
            return host.AddComponent<T>();
        }

        /// <summary>
        /// cached 가 살아 있으면 그대로, 아니면 새 호스트를 만들어 cached 에 넣고 돌려줍니다.
        /// 앱 종료 중에는 만들지 않고 null 을 돌려줍니다(종료 중에 만들면 정리되지 않은 GameObject 가 남습니다).
        /// </summary>
        public static T GetOrCreate<T>(ref T cached, string name, HideFlags hideFlags = HideFlags.None) where T : Component
        {
            if (cached != null)
            {
                return cached;
            }

            if (AppLifecycle.IsQuitting)
            {
                return null;
            }

            cached = Create<T>(name, hideFlags);
            return cached;
        }

        /// <summary>cached 가 self 면 비웁니다. 공용 인스턴스의 OnDestroy 에서 불러 다음 접근 때 새로 만들게 합니다.</summary>
        public static void Release<T>(ref T cached, T self) where T : Component
        {
            if (cached == self)
            {
                cached = null;
            }
        }

        #endregion
    }
}
