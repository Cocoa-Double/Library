using System;
using System.Collections.Generic;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    public partial class AssetLoader/*.Query*/
    {
        #region Public API - Query

        /// <summary>로드가 끝난 에셋을 동기로 가져옵니다. 없거나 로드 중이면 null 입니다. 참조는 바뀌지 않습니다.</summary>
        public T Get<T>(string key) where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

            if (_entryByKey.TryGetValue(AssetCacheKey.ForAsset<T>(key), out AssetEntry entry) && entry.State == EntryState.Loaded)
            {
                return entry.Asset as T;
            }

            return null;
        }

        /// <summary>로드가 끝난 에셋을 동기로 가져옵니다. 참조는 바뀌지 않습니다.</summary>
        public bool TryGet<T>(string key, out T asset) where T : Object
        {
            asset = Get<T>(key);
            return asset != null;
        }

        /// <summary>캐시에 있는지 확인합니다. 로드 중인 항목도 true 입니다.</summary>
        public bool IsCached<T>(string key) where T : Object
        {
            return !string.IsNullOrEmpty(key) && _entryByKey.ContainsKey(AssetCacheKey.ForAsset<T>(key));
        }

        /// <summary>현재 참조 카운트. 캐시에 없으면 0 입니다.</summary>
        public int GetRefCount<T>(string key) where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                return 0;
            }

            return _entryByKey.TryGetValue(AssetCacheKey.ForAsset<T>(key), out AssetEntry entry) ? entry.RefCount : 0;
        }

        /// <summary>
        /// 캐시에 있는 모든 항목의 상태를 result 에 채웁니다. 디버깅과 모니터링 용도입니다.
        /// </summary>
        /// <param name="result">결과를 받을 목록. 기존 내용은 지웁니다.</param>
        /// <returns>채운 항목 수.</returns>
        public int GetLoadedAssetsInfo(List<LoadedAssetInfo> result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            result.Clear();
            foreach (AssetEntry entry in _entryByKey.Values)
            {
                result.Add(new LoadedAssetInfo(entry.Key, entry.RefCount, entry.State == EntryState.Loaded, entry.LoadedAt));
            }

            return result.Count;
        }

        #endregion
    }
}
