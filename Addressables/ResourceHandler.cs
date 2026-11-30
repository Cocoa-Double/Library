using System;
using System.Threading;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    /// <summary>
    /// async/await 없이 콜백으로 결과를 받는 에셋 로드 API 입니다.
    /// 내부에서 <see cref="Loader"/> 를 쓰므로 참조 카운트 규칙은 AssetLoader 와 같습니다. 성공 콜백을 받은 만큼 Release 해야 합니다.
    /// </summary>
    /// <remarks>
    /// 실패하면 onFailed 를 부릅니다. 로드 실패 자체는 AssetLoader 가 에러 로그로 남기므로 이 클래스는 같은 실패를 다시 기록하지 않습니다.
    /// 키가 비어 있는 것처럼 로더까지 가지 않은 오류는 onFailed 가 없을 때 여기서 에러 로그를 남깁니다.
    /// 취소되었거나 owner 가 파괴되었으면 어떤 콜백도 부르지 않으며 참조도 남기지 않습니다.
    /// 콜백에서 난 예외는 로그로 남기고 삼킵니다. 이미 참조를 넘긴 뒤라 로더 상태에는 영향이 없습니다.
    /// </remarks>
    public static class ResourceHandler
    {
        #region Static

        private static AssetLoader _loader;

        /// <summary>
        /// 사용할 로더. 지정하지 않으면 AssetLoader.Default 입니다.
        /// 요청마다 호출 시점의 로더를 잡아 두므로, 도중에 바꿔도 진행 중인 요청은 원래 로더에서 끝납니다. 다만 Release 는 바꾼 로더로 가므로 바꾸기 전 참조는 원래 로더에 직접 해제해야 합니다.
        /// </summary>
        public static AssetLoader Loader
        {
            get { return _loader ?? AssetLoader.Default; }
            set { _loader = value; }
        }

        #endregion

        #region Initialization

        //== 도메인 리로드를 끈 상태로 플레이를 다시 시작하면 이전 실행의 로더를 계속 가리키게 됩니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _loader = null;
        }

        #endregion

        #region Public API - Load

        /// <summary>에셋을 로드하고 끝나면 콜백을 부릅니다.</summary>
        /// <param name="key">Addressables 키.</param>
        /// <param name="onLoaded">성공 시 호출됩니다. 이후 Release{T}(key) 를 한 번 호출해야 합니다.</param>
        /// <param name="onFailed">실패 시 호출됩니다. 생략할 수 있습니다.</param>
        public static void Load<T>(string key, Action<T> onLoaded, Action<Exception> onFailed = null)
            where T : Object
        {
            Load(key, onLoaded, onFailed, CancellationToken.None);
        }

        /// <summary>취소할 수 있는 로드. 취소되면 콜백을 부르지 않습니다.</summary>
        public static void Load<T>(string key, Action<T> onLoaded, Action<Exception> onFailed, CancellationToken cancellationToken)
            where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            LoadAndDispatchAsync(Loader, null, key, onLoaded, onFailed, cancellationToken).Forget();
        }

        /// <summary>
        /// owner 의 수명에 묶인 로드. owner 가 파괴되면 콜백을 부르지 않고 참조도 남기지 않습니다.
        /// 성공 콜백을 받은 뒤의 해제는 호출자 책임입니다. owner 파괴 시 자동 해제가 필요하면 AssetLoader.LoadForAsync 를 쓰세요.
        /// </summary>
        public static void LoadFor<T>(MonoBehaviour owner, string key, Action<T> onLoaded, Action<Exception> onFailed = null)
            where T : Object
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            LoadAndDispatchAsync(Loader, owner, key, onLoaded, onFailed, owner.GetCancellationTokenOnDestroy()).Forget();
        }

        #endregion

        #region Public API - Instantiate

        /// <summary>
        /// 프리팹 인스턴스를 만들어 콜백으로 넘깁니다. 프리팹 참조가 남으므로 인스턴스를 정리한 뒤 Release{GameObject}(key) 를 호출해야 합니다.
        /// </summary>
        public static void Instantiate(
            string key,
            Action<GameObject> onInstantiated,
            Action<Exception> onFailed = null,
            Transform parent = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            InstantiateAndDispatchAsync(Loader, null, key, parent, false, Vector3.zero, Quaternion.identity, onInstantiated, onFailed, CancellationToken.None).Forget();
        }

        /// <summary>위치와 회전을 지정해 인스턴스를 만듭니다. Awake 와 OnEnable 이 지정한 위치에서 불립니다.</summary>
        public static void Instantiate(
            string key,
            Vector3 position,
            Quaternion rotation,
            Action<GameObject> onInstantiated,
            Action<Exception> onFailed = null,
            Transform parent = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            InstantiateAndDispatchAsync(Loader, null, key, parent, true, position, rotation, onInstantiated, onFailed, CancellationToken.None).Forget();
        }

        /// <summary>
        /// 인스턴스를 만들고 지정한 컴포넌트를 넘깁니다. 컴포넌트가 없으면 인스턴스를 파괴하고 프리팹 참조도 해제한 뒤 onFailed 를 부릅니다.
        /// </summary>
        public static void Instantiate<TComponent>(
            string key,
            Action<TComponent> onInstantiated,
            Action<Exception> onFailed = null,
            Transform parent = null)
            where TComponent : Component
        {
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            InstantiateComponentAndDispatchAsync(Loader, key, parent, onInstantiated, onFailed).Forget();
        }

        /// <summary>
        /// owner 의 수명에 묶인 인스턴스화. 완료 시점에 owner 가 파괴됐으면 인스턴스를 파괴하고 프리팹 참조도 해제합니다.
        /// </summary>
        public static void InstantiateFor(
            MonoBehaviour owner,
            string key,
            Action<GameObject> onInstantiated,
            Action<Exception> onFailed = null,
            Transform parent = null)
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            InstantiateAndDispatchAsync(Loader, owner, key, parent, false, Vector3.zero, Quaternion.identity, onInstantiated, onFailed, owner.GetCancellationTokenOnDestroy()).Forget();
        }

        #endregion

        #region Public API - Release

        /// <summary><see cref="Loader"/> 의 Release{T} 로 넘깁니다.</summary>
        public static bool Release<T>(string key) where T : Object
        {
            return Loader.Release<T>(key);
        }

        /// <summary><see cref="Loader"/> 의 ReleaseByLabel{T} 로 넘깁니다.</summary>
        public static bool ReleaseByLabel<T>(string label) where T : Object
        {
            return Loader.ReleaseByLabel<T>(label);
        }

        #endregion

        #region Private Helpers

        //== owner 를 넘겼는데 이미 파괴된 경우. owner != null 은 Unity 의 == 를 타서 파괴된 owner 도 null 로 보므로 ReferenceEquals 로 넘겼는지를 따로 봅니다.
        private static bool IsOwnerGone(MonoBehaviour owner)
        {
            return !ReferenceEquals(owner, null) && owner == null;
        }

        private static async UniTaskVoid LoadAndDispatchAsync<T>(
            AssetLoader loader,
            MonoBehaviour owner,
            string key,
            Action<T> onLoaded,
            Action<Exception> onFailed,
            CancellationToken cancellationToken)
            where T : Object
        {
            T asset;
            try
            {
                asset = await loader.LoadAsync<T>(key, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                //== 취소는 실패가 아닙니다. 참조는 로더가 이미 정리했으므로 콜백 없이 끝냅니다.
                return;
            }
            catch (Exception e)
            {
                HandleError(key, e, onFailed);
                return;
            }

            if (asset == null)
            {
                HandleError(key, new InvalidOperationException($"'{key}' 를 {typeof(T).Name} 로 로드하지 못했습니다."), onFailed, false);
                return;
            }

            //== 로드 완료와 취소가 엇갈린 경우입니다. 콜백을 부르지 않으므로 받은 참조를 여기서 돌려줘야 누수가 없습니다.
            if (IsOwnerGone(owner) || cancellationToken.IsCancellationRequested)
            {
                loader.Release<T>(key);
                return;
            }

            try
            {
                onLoaded?.Invoke(asset);
            }
            catch (Exception e)
            {
                Log.Error($"[ResourceHandler] '{key}' 의 onLoaded 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        private static async UniTaskVoid InstantiateAndDispatchAsync(
            AssetLoader loader,
            MonoBehaviour owner,
            string key,
            Transform parent,
            bool usePose,
            Vector3 position,
            Quaternion rotation,
            Action<GameObject> onInstantiated,
            Action<Exception> onFailed,
            CancellationToken cancellationToken)
        {
            GameObject instance;
            try
            {
                instance = usePose
                    ? await loader.InstantiateAsync(key, position, rotation, parent, cancellationToken)
                    : await loader.InstantiateAsync(key, parent, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                //== 취소는 실패가 아닙니다. 참조는 로더가 이미 정리했으므로 콜백 없이 끝냅니다.
                return;
            }
            catch (Exception e)
            {
                HandleError(key, e, onFailed);
                return;
            }

            if (instance == null)
            {
                HandleError(key, new InvalidOperationException($"'{key}' 인스턴스를 만들지 못했습니다."), onFailed, false);
                return;
            }

            if (IsOwnerGone(owner) || cancellationToken.IsCancellationRequested)
            {
                Object.Destroy(instance);
                loader.Release<GameObject>(key);
                return;
            }

            try
            {
                onInstantiated?.Invoke(instance);
            }
            catch (Exception e)
            {
                Log.Error($"[ResourceHandler] '{key}' 의 onInstantiated 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        private static async UniTaskVoid InstantiateComponentAndDispatchAsync<TComponent>(
            AssetLoader loader,
            string key,
            Transform parent,
            Action<TComponent> onInstantiated,
            Action<Exception> onFailed)
            where TComponent : Component
        {
            TComponent component;
            try
            {
                //== 컴포넌트가 없을 때의 인스턴스 파괴와 참조 해제는 로더가 처리합니다.
                component = await loader.InstantiateAsync<TComponent>(key, parent, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                //== 취소는 실패가 아닙니다. 참조는 로더가 이미 정리했으므로 콜백 없이 끝냅니다.
                return;
            }
            catch (Exception e)
            {
                HandleError(key, e, onFailed);
                return;
            }

            if (component == null)
            {
                HandleError(key, new InvalidOperationException($"'{key}' 에서 {typeof(TComponent).Name} 인스턴스를 만들지 못했습니다."), onFailed, false);
                return;
            }

            try
            {
                onInstantiated?.Invoke(component);
            }
            catch (Exception e)
            {
                Log.Error($"[ResourceHandler] '{key}' 의 onInstantiated 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        //== logWhenUnhandled 가 false 면 AssetLoader 가 이미 원인을 기록한 실패라 onFailed 가 없어도 다시 기록하지 않습니다.
        private static void HandleError(string key, Exception exception, Action<Exception> onFailed, bool logWhenUnhandled = true)
        {
            if (onFailed == null)
            {
                if (logWhenUnhandled)
                {
                    Log.Error($"[ResourceHandler] '{key}' 요청 실패: {exception.Message}", LogColor.Red);
                }

                return;
            }

            try
            {
                onFailed.Invoke(exception);
            }
            catch (Exception e)
            {
                Log.Error($"[ResourceHandler] '{key}' 의 onFailed 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        #endregion
    }
}
