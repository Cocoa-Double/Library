using System;
using System.Threading;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    public static partial class AssetGroupManager/*.Prefab*/
    {
        #region Public API - Prefab

        /// <summary>프리팹을 로드만 하고 그룹에 등록합니다. 인스턴스는 만들지 않습니다.</summary>
        public static void LoadPrefab(string key, Action<GameObject> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            Load(key, onLoaded, group, onFailed);
        }

        #endregion

        #region Public API - Instantiate

        /// <summary>
        /// 프리팹 인스턴스를 만들고 프리팹 참조를 그룹에 등록합니다.
        /// 인스턴스 자체는 추적하지 않으므로 그룹을 해제하기 전에 직접 파괴해야 합니다.
        /// </summary>
        public static void Instantiate(string key, Action<GameObject> onInstantiated, Transform parent = null, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            if (AssetCallbackDispatcher.RejectEmptyKey(LogTag, key, onFailed))
            {
                return;
            }

            InstantiateAndTrackAsync(ResourceHandler.Loader, key, parent, false, Vector3.zero, Quaternion.identity, ResolveGroup(group), onInstantiated, onFailed).Forget();
        }

        /// <summary>위치와 회전을 지정해 인스턴스를 만듭니다. 등록 규칙은 다른 오버로드와 같습니다.</summary>
        public static void Instantiate(string key, Vector3 position, Quaternion rotation, Action<GameObject> onInstantiated, Transform parent = null, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            if (AssetCallbackDispatcher.RejectEmptyKey(LogTag, key, onFailed))
            {
                return;
            }

            InstantiateAndTrackAsync(ResourceHandler.Loader, key, parent, true, position, rotation, ResolveGroup(group), onInstantiated, onFailed).Forget();
        }

        /// <summary>
        /// 인스턴스를 만들고 지정한 컴포넌트를 넘깁니다. 그룹에는 프리팹(GameObject) 키가 등록됩니다.
        /// 컴포넌트가 없으면 인스턴스를 파괴하고 참조를 해제한 뒤 onFailed 를 부릅니다.
        /// </summary>
        public static void Instantiate<TComponent>(string key, Action<TComponent> onInstantiated, Transform parent = null, string group = DefaultGroup, Action<Exception> onFailed = null)
            where TComponent : Component
        {
            if (AssetCallbackDispatcher.RejectEmptyKey(LogTag, key, onFailed))
            {
                return;
            }

            InstantiateComponentAndTrackAsync(ResourceHandler.Loader, key, parent, ResolveGroup(group), onInstantiated, onFailed).Forget();
        }

        #endregion

        #region Private Helpers - Instantiate

        private static async UniTaskVoid InstantiateAndTrackAsync(
            AssetLoader loader,
            string key,
            Transform parent,
            bool usePose,
            Vector3 position,
            Quaternion rotation,
            string group,
            Action<GameObject> onInstantiated,
            Action<Exception> onFailed)
        {
            GroupState state = BeginPending(group, out int generation);
            GameObject instance;

            try
            {
                UniTask<GameObject> operation = usePose
                    ? loader.InstantiateAsync(key, position, rotation, parent, CancellationToken.None)
                    : loader.InstantiateAsync(key, parent, CancellationToken.None);
                instance = await AssetCallbackDispatcher.AwaitResultAsync(operation, AssetRequestKind.Instantiate, LogTag, key, onFailed);
                if (instance == null || !TryTrackInstance(state, generation, loader, key, group, instance))
                {
                    return;
                }
            }
            finally
            {
                EndPending(group, state);
            }

            AssetCallbackDispatcher.InvokeSafe(onInstantiated, instance, LogTag, key, null);
        }

        private static async UniTaskVoid InstantiateComponentAndTrackAsync<TComponent>(
            AssetLoader loader,
            string key,
            Transform parent,
            string group,
            Action<TComponent> onInstantiated,
            Action<Exception> onFailed)
            where TComponent : Component
        {
            GroupState state = BeginPending(group, out int generation);
            TComponent component;

            try
            {
                //== 컴포넌트가 없을 때의 인스턴스 파괴와 참조 해제, 에러 로그는 로더가 처리합니다.
                component = await AssetCallbackDispatcher.AwaitResultAsync(
                    loader.InstantiateAsync<TComponent>(key, parent, CancellationToken.None), AssetRequestKind.InstantiateComponent, LogTag, key, onFailed);
                if (component == null || !TryTrackInstance(state, generation, loader, key, group, component.gameObject))
                {
                    return;
                }
            }
            finally
            {
                EndPending(group, state);
            }

            AssetCallbackDispatcher.InvokeSafe(onInstantiated, component, LogTag, key, null);
        }

        //== 그룹에 프리팹(GameObject) 참조를 등록합니다. 그 사이 그룹이 해제됐으면 인스턴스를 파괴하고 참조를 돌려준 뒤 false 입니다.
        private static bool TryTrackInstance(GroupState state, int generation, AssetLoader loader, string key, string group, GameObject instance)
        {
            if (TryTrack(state, generation, loader, AssetCacheKey.ForAsset<GameObject>(key)))
            {
                return true;
            }

            Object.Destroy(instance);
            loader.Release<GameObject>(key);
            Log.Info($"[AssetGroupManager] '{group}' 그룹이 인스턴스화 도중 해제되어 '{key}' 인스턴스를 파괴합니다.");
            return false;
        }

        #endregion
    }
}
