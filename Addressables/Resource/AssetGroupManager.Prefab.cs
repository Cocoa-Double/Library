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
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            InstantiateAndTrackAsync(ResourceHandler.Loader, key, parent, false, Vector3.zero, Quaternion.identity, ResolveGroup(group), onInstantiated, onFailed).Forget();
        }

        /// <summary>위치와 회전을 지정해 인스턴스를 만듭니다. 등록 규칙은 다른 오버로드와 같습니다.</summary>
        public static void Instantiate(string key, Vector3 position, Quaternion rotation, Action<GameObject> onInstantiated, Transform parent = null, string group = DefaultGroup, Action<Exception> onFailed = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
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
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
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
                try
                {
                    instance = usePose
                        ? await loader.InstantiateAsync(key, position, rotation, parent, CancellationToken.None)
                        : await loader.InstantiateAsync(key, parent, CancellationToken.None);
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

                if (!TryTrack(state, generation, loader, AssetCacheKey.ForAsset<GameObject>(key)))
                {
                    Object.Destroy(instance);
                    loader.Release<GameObject>(key);
                    Log.Info($"[AssetGroupManager] '{group}' 그룹이 인스턴스화 도중 해제되어 '{key}' 인스턴스를 파괴합니다.");
                    return;
                }
            }
            finally
            {
                EndPending(group, state);
            }

            InvokeSafe(onInstantiated, instance, key);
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
                try
                {
                    //== 컴포넌트가 없을 때의 인스턴스 파괴와 참조 해제, 에러 로그는 로더가 처리합니다.
                    component = await loader.InstantiateAsync<TComponent>(key, parent, CancellationToken.None);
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

                if (!TryTrack(state, generation, loader, AssetCacheKey.ForAsset<GameObject>(key)))
                {
                    Object.Destroy(component.gameObject);
                    loader.Release<GameObject>(key);
                    Log.Info($"[AssetGroupManager] '{group}' 그룹이 인스턴스화 도중 해제되어 '{key}' 인스턴스를 파괴합니다.");
                    return;
                }
            }
            finally
            {
                EndPending(group, state);
            }

            InvokeSafe(onInstantiated, component, key);
        }

        #endregion
    }
}
