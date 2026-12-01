using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Assets;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// Addressables 프리팹을 로드해 Factory 에 등록하는 브리지입니다.
    /// 자신이 로드한 키와 라벨만 기억해 두었다가 정확히 그만큼만 해제합니다. Factory 와 AssetLoader 는 서로를 모릅니다.
    /// </summary>
    /// <remarks>
    /// 이미 로드했거나 지금 로드 중인 키나 라벨을 다시 요청하면, 기다리지 않고 경고를 남긴 뒤 바로 실패(false 또는 0)를 돌려줍니다.
    /// Factory 의 데이터는 ID 당 하나뿐이라, 같은 키를 두 번 로드해 참조만 2 가 되면 한쪽을 해제할 방법이 없기 때문입니다.
    /// 다시 로드하려면 먼저 ReleaseKey 나 ReleaseLabel 을 호출하세요.
    /// <para>
    /// 프리팹은 GameObject 로 로드한 뒤 T 컴포넌트를 꺼냅니다. Addressables 는 위치의 리소스 타입이 GameObject 인 프리팹을 컴포넌트 타입으로 요청하면 키를 찾지 못합니다.
    /// 그래서 해제도 GameObject 키로 합니다.
    /// </para>
    /// <para>
    /// 참조마다 받은 시점의 AssetLoader 세대를 기억했다가 해제할 때 함께 넘깁니다. 그 사이 로더의 ReleaseAll 이 불렸다면 해제는 아무 일도 하지 않습니다.
    /// 이와 별개로 이 브리지의 ReleaseAll 도 자체 세대를 올려, 그 전에 시작된 로드가 끝나면 등록하지 않고 바로 해제합니다.
    /// </para>
    /// <para>
    /// 키나 라벨마다 자신이 Factory 에 등록한 데이터를 기억했다가, 해제할 때 Factory.RemoveData 로 등록을 먼저 지우고 에셋을 해제합니다.
    /// 그 사이 같은 ID 가 다른 데이터로 다시 등록됐다면 그 등록은 건드리지 않습니다.
    /// 풀에 있던 인스턴스는 이때 파괴되고, 나가 있던 인스턴스는 Return 할 때 파괴됩니다.
    /// 나가 있는 인스턴스는 언로드된 에셋을 참조하게 되므로, 해제하기 전에 회수하세요.
    /// </para>
    /// <para>
    /// AssetLoader 의 ReleaseAll 을 직접 부르면 에셋은 언로드되지만 이 브리지의 기록과 Factory 등록은 남습니다.
    /// 그 로더를 함께 쓰는 중이라면 이 브리지의 ReleaseAll 도 같이 불러 주세요.
    /// </para>
    /// <para>
    /// 로드 실패는 AssetLoader 가 에러 로그로 남기므로 이 클래스는 같은 실패를 다시 기록하지 않습니다. 모든 메서드는 메인 스레드에서 호출해야 합니다.
    /// </para>
    /// </remarks>
    public class FactoryLoader<T> where T : FactoryObject
    {
        #region Fields

        private readonly Factory<T> _factory;
        private readonly AssetLoader _assetLoader;

        //== 로드한 키/라벨 -> 참조 세대와 등록한 데이터. 중복 로드를 거부하므로 횟수는 세지 않습니다.
        private readonly Dictionary<string, LoadRecord> _recordByKey = new Dictionary<string, LoadRecord>();
        private readonly Dictionary<string, LoadRecord> _recordByLabel = new Dictionary<string, LoadRecord>();

        //== 로드 중인 키와 라벨. 완료 전에 같은 요청이 또 오면 둘 다 중복 검사를 통과해 참조가 하나 새는 것을 막습니다.
        private readonly HashSet<string> _pendingKeys = new HashSet<string>();
        private readonly HashSet<string> _pendingLabels = new HashSet<string>();

        //== 이 브리지의 ReleaseAll 횟수. AssetLoader 의 세대와는 별개로, 브리지를 비운 뒤에 끝난 로드를 등록하지 않기 위한 값입니다.
        private int _releaseAllCount;

        #endregion

        #region Nested Types

        //== 참조를 받았을 때의 AssetLoader 세대와, 그 참조로 Factory 에 등록한 데이터. 키는 Single 하나, 라벨은 Multiple 목록을 씁니다.
        private readonly struct LoadRecord
        {
            public readonly int Generation;
            public readonly T Single;
            public readonly List<T> Multiple;

            public LoadRecord(int generation, T single)
            {
                Generation = generation;
                Single = single;
                Multiple = null;
            }

            public LoadRecord(int generation, List<T> multiple)
            {
                Generation = generation;
                Single = null;
                Multiple = multiple;
            }
        }

        #endregion

        #region Properties

        /// <summary>대상 Factory.</summary>
        public Factory<T> Factory
        {
            get { return _factory; }
        }

        /// <summary>사용 중인 AssetLoader.</summary>
        public AssetLoader AssetLoader
        {
            get { return _assetLoader; }
        }

        /// <summary>이 로더가 로드해 등록한 개별 키 수.</summary>
        public int LoadedKeyCount
        {
            get { return _recordByKey.Count; }
        }

        /// <summary>이 로더가 로드해 등록한 라벨 수.</summary>
        public int LoadedLabelCount
        {
            get { return _recordByLabel.Count; }
        }

        #endregion

        #region Initialization

        /// <param name="factory">데이터를 등록할 Factory.</param>
        /// <param name="assetLoader">사용할 로더. null 이면 AssetLoader.Default 입니다.</param>
        public FactoryLoader(Factory<T> factory, AssetLoader assetLoader = null)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _assetLoader = assetLoader ?? AssetLoader.Default;
        }

        #endregion

        #region Public API - Load

        /// <summary>
        /// 키 하나를 로드해 Factory 에 등록합니다.
        /// </summary>
        /// <returns>
        /// 등록했으면 true. 이미 로드했거나 로드 중인 키(기다리지 않음), 로드 실패, 컴포넌트 없음, Factory 에 같은 ID 가 이미 있음이면 false 입니다.
        /// </returns>
        public async UniTask<bool> LoadFromKeyAsync(string key, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("키가 비어 있습니다.", nameof(key));
            }

            if (_recordByKey.ContainsKey(key) || _pendingKeys.Contains(key))
            {
                Log.Warning($"[FactoryLoader<{typeof(T).Name}>] '{key}' 는 이미 로드했거나 로드 중이라 건너뜁니다.", LogColor.Yellow);
                return false;
            }

            int releaseAllCount = _releaseAllCount;
            GameObject prefab;

            _pendingKeys.Add(key);
            try
            {
                prefab = await _assetLoader.LoadAsync<GameObject>(key, cancellationToken);
            }
            finally
            {
                _pendingKeys.Remove(key);
            }

            //== 실패 원인은 AssetLoader 가 기록했습니다.
            if (prefab == null)
            {
                return false;
            }

            if (releaseAllCount != _releaseAllCount || !TryInsert(prefab, key, out T data))
            {
                _assetLoader.Release<GameObject>(key);
                return false;
            }

            //== 결과를 받은 지금의 세대가 이 참조의 세대입니다.
            _recordByKey.Add(key, new LoadRecord(_assetLoader.Generation, data));
            return true;
        }

        /// <summary>
        /// 여러 키를 병렬로 로드해 등록합니다. 이미 로드했거나 로드 중인 키(기다리지 않음)와 인자 안의 중복은 건너뜁니다.
        /// 일부가 실패해도 나머지는 계속 진행합니다.
        /// </summary>
        /// <returns>실제로 등록한 수.</returns>
        public async UniTask<int> LoadFromKeysAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default)
        {
            if (keys == null)
            {
                throw new ArgumentNullException(nameof(keys));
            }

            //== 키를 모두 모은 뒤에 로드 중 표시를 합니다. 열거 도중 예외가 나도 _pendingKeys 에 표시가 남지 않습니다.
            List<string> uniqueKeys = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            int skippedCount = 0;
            foreach (string key in keys)
            {
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (_recordByKey.ContainsKey(key) || _pendingKeys.Contains(key) || !seen.Add(key))
                {
                    skippedCount++;
                    continue;
                }

                uniqueKeys.Add(key);
            }

            if (skippedCount > 0)
            {
                Log.Warning($"[FactoryLoader<{typeof(T).Name}>] 중복이거나 이미 로드했거나 로드 중인 키 {skippedCount} 개를 건너뜁니다.", LogColor.Yellow);
            }

            if (uniqueKeys.Count == 0)
            {
                return 0;
            }

            int releaseAllCount = _releaseAllCount;
            GameObject[] prefabs;

            _pendingKeys.UnionWith(uniqueKeys);
            try
            {
                prefabs = await _assetLoader.LoadMultipleAsync<GameObject>(uniqueKeys, cancellationToken);
            }
            finally
            {
                _pendingKeys.ExceptWith(uniqueKeys);
            }

            int generation = _assetLoader.Generation;
            int successCount = 0;
            for (int i = 0; i < prefabs.Length; i++)
            {
                //== 실패한 키는 AssetLoader 가 기록했습니다.
                if (prefabs[i] == null)
                {
                    continue;
                }

                string key = uniqueKeys[i];
                if (releaseAllCount != _releaseAllCount || !TryInsert(prefabs[i], key, out T data))
                {
                    _assetLoader.Release<GameObject>(key);
                    continue;
                }

                _recordByKey.Add(key, new LoadRecord(generation, data));
                successCount++;
            }

            return successCount;
        }

        /// <summary>
        /// 라벨에 속한 프리팹을 모두 로드해 등록합니다. 참조는 라벨 단위로 하나입니다.
        /// 이미 로드했거나 로드 중인 라벨이면 기다리지 않고 0 을 돌려줍니다. 등록된 항목이 하나도 없으면 라벨 참조를 바로 해제합니다.
        /// </summary>
        /// <returns>실제로 등록한 수.</returns>
        public async UniTask<int> LoadFromLabelAsync(string label, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(label))
            {
                throw new ArgumentException("라벨이 비어 있습니다.", nameof(label));
            }

            if (_recordByLabel.ContainsKey(label) || _pendingLabels.Contains(label))
            {
                Log.Warning($"[FactoryLoader<{typeof(T).Name}>] 라벨 '{label}' 은 이미 로드했거나 로드 중이라 건너뜁니다.", LogColor.Yellow);
                return 0;
            }

            int releaseAllCount = _releaseAllCount;
            IReadOnlyList<GameObject> prefabs;

            _pendingLabels.Add(label);
            try
            {
                prefabs = await _assetLoader.LoadByLabelAsync<GameObject>(label, cancellationToken);
            }
            finally
            {
                _pendingLabels.Remove(label);
            }

            //== 실패 원인은 AssetLoader 가 기록했습니다.
            if (prefabs == null)
            {
                return 0;
            }

            if (releaseAllCount != _releaseAllCount)
            {
                _assetLoader.ReleaseByLabel<GameObject>(label);
                return 0;
            }

            List<T> registered = new List<T>(prefabs.Count);
            for (int i = 0; i < prefabs.Count; i++)
            {
                if (prefabs[i] != null && TryInsert(prefabs[i], label, out T data))
                {
                    registered.Add(data);
                }
            }

            //== 성공한 라벨 로드는 항목이 0 개여도 참조를 하나 잡습니다. 추적하지 않을 거라면 여기서 돌려줘야 합니다.
            if (registered.Count == 0)
            {
                Log.Warning($"[FactoryLoader<{typeof(T).Name}>] 라벨 '{label}' 에서 등록할 프리팹이 없어 바로 해제합니다.", LogColor.Yellow);
                _assetLoader.ReleaseByLabel<GameObject>(label);
                return 0;
            }

            _recordByLabel.Add(label, new LoadRecord(_assetLoader.Generation, registered));
            return registered.Count;
        }

        /// <summary>
        /// 키를 로드해 등록한 뒤 Factory.Preload 로 풀을 미리 채웁니다. 이미 로드한 키면 로드를 건너뛰고 Preload 만 합니다.
        /// 지금 로드 중인 키면 기다리지 않고 false 를 돌려줍니다. Addressables 키와 FactoryObject.ID 는 다를 수 있으므로 둘 다 받습니다.
        /// </summary>
        /// <param name="key">Addressables 키.</param>
        /// <param name="id">Factory 에서 쓰는 ID (FactoryObject.ID).</param>
        /// <param name="preloadCount">미리 만들 인스턴스 수.</param>
        /// <param name="objectsPerYield">몇 개 만들 때마다 한 프레임 쉴지.</param>
        /// <param name="cancellationToken">취소 토큰. Preload 시작 전까지만 확인합니다.</param>
        /// <returns>로드와 Preload 를 모두 마쳤으면 true.</returns>
        public async UniTask<bool> LoadAndPreloadAsync(
            string key,
            string id,
            int preloadCount,
            int objectsPerYield = 1,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(id))
            {
                throw new ArgumentException("id 가 비어 있습니다.", nameof(id));
            }

            if (preloadCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(preloadCount), "preloadCount 는 0 이상이어야 합니다.");
            }

            if (!HasLoadedKey(key) && !await LoadFromKeyAsync(key, cancellationToken))
            {
                return false;
            }

            if (!_factory.IsExist(id))
            {
                Log.Error($"[FactoryLoader<{typeof(T).Name}>] '{key}' 를 로드했지만 Factory 에 ID '{id}' 가 없습니다. 프리팹의 FactoryObject.ID 를 확인하세요.", LogColor.Red);
                return false;
            }

            if (preloadCount > 0)
            {
                //== Factory.Preload 는 취소를 받지 않으므로 시작 전에만 확인합니다.
                cancellationToken.ThrowIfCancellationRequested();
                await _factory.Preload(id, preloadCount, objectsPerYield);

                //== Preload 도중 해제되면 Preload 는 조용히 멈추므로, 끝난 뒤 등록이 그대로인지 다시 확인합니다.
                if (!HasLoadedKey(key) || !_factory.IsExist(id))
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region Public API - Release

        /// <summary>
        /// 이 로더가 로드한 키와 라벨을 모두 해제합니다. 로드 중이던 요청은 끝나는 즉시 해제되고 등록되지 않습니다.
        /// </summary>
        /// <remarks>이 로더가 등록한 데이터는 Factory 에서 먼저 지웁니다.</remarks>
        public void ReleaseAll()
        {
            _releaseAllCount++;

            //== 지역 복사본을 만들고 원본을 먼저 비운 뒤 해제합니다. 해제 중 이벤트 구독자가 이 브리지로 다시 로드해도 순회가 깨지지 않습니다.
            KeyValuePair<string, LoadRecord>[] keys = ToArrayAndClear(_recordByKey);
            KeyValuePair<string, LoadRecord>[] labels = ToArrayAndClear(_recordByLabel);

            for (int i = 0; i < keys.Length; i++)
            {
                RemoveFromFactory(keys[i].Value);
                _assetLoader.Release(AssetCacheKey.ForAsset<GameObject>(keys[i].Key), keys[i].Value.Generation);
            }

            for (int i = 0; i < labels.Length; i++)
            {
                RemoveFromFactory(labels[i].Value);
                _assetLoader.Release(AssetCacheKey.ForLabel<GameObject>(labels[i].Key), labels[i].Value.Generation);
            }
        }

        /// <summary>키 하나를 해제하고 그 키로 등록한 데이터를 Factory 에서 지웁니다. 이후 같은 키를 다시 로드할 수 있습니다.</summary>
        /// <returns>이 로더가 로드한 키였으면 true.</returns>
        public bool ReleaseKey(string key)
        {
            if (string.IsNullOrEmpty(key) || !_recordByKey.Remove(key, out LoadRecord record))
            {
                return false;
            }

            RemoveFromFactory(record);
            _assetLoader.Release(AssetCacheKey.ForAsset<GameObject>(key), record.Generation);
            return true;
        }

        /// <summary>라벨 하나를 해제하고 그 라벨로 등록한 데이터를 Factory 에서 지웁니다. 이후 같은 라벨을 다시 로드할 수 있습니다.</summary>
        /// <returns>이 로더가 로드한 라벨이었으면 true.</returns>
        public bool ReleaseLabel(string label)
        {
            if (string.IsNullOrEmpty(label) || !_recordByLabel.Remove(label, out LoadRecord record))
            {
                return false;
            }

            RemoveFromFactory(record);
            _assetLoader.Release(AssetCacheKey.ForLabel<GameObject>(label), record.Generation);
            return true;
        }

        #endregion

        #region Public API - Query

        /// <summary>이 로더로 로드한 키인지 확인합니다.</summary>
        public bool HasLoadedKey(string key)
        {
            return !string.IsNullOrEmpty(key) && _recordByKey.ContainsKey(key);
        }

        /// <summary>이 로더로 로드한 라벨인지 확인합니다.</summary>
        public bool HasLoadedLabel(string label)
        {
            return !string.IsNullOrEmpty(label) && _recordByLabel.ContainsKey(label);
        }

        /// <summary>로드한 키를 result 에 채웁니다. 기존 내용은 지웁니다.</summary>
        /// <returns>채운 수.</returns>
        public int GetLoadedKeys(List<string> result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            result.Clear();
            result.AddRange(_recordByKey.Keys);
            return result.Count;
        }

        /// <summary>로드한 라벨을 result 에 채웁니다. 기존 내용은 지웁니다.</summary>
        /// <returns>채운 수.</returns>
        public int GetLoadedLabels(List<string> result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            result.Clear();
            result.AddRange(_recordByLabel.Keys);
            return result.Count;
        }

        #endregion

        #region Private Helpers

        private static KeyValuePair<string, LoadRecord>[] ToArrayAndClear(Dictionary<string, LoadRecord> source)
        {
            KeyValuePair<string, LoadRecord>[] copy = new KeyValuePair<string, LoadRecord>[source.Count];
            ((ICollection<KeyValuePair<string, LoadRecord>>)source).CopyTo(copy, 0);
            source.Clear();
            return copy;
        }

        //== 에셋을 해제하기 전에 등록을 지웁니다. 풀에 남은 인스턴스가 언로드된 에셋을 참조하지 않게 하려는 순서입니다.
        //== 지금 등록된 데이터가 이 로더가 넣은 것일 때만 지우므로, 같은 ID 로 다시 등록된 다른 데이터는 남습니다.
        private void RemoveFromFactory(LoadRecord record)
        {
            //== 에셋이 이미 언로드돼 Unity 기준으로 null 이어도 지워야 하므로 참조로 확인합니다.
            if (!ReferenceEquals(record.Single, null))
            {
                _factory.RemoveData(record.Single);
            }

            if (record.Multiple != null)
            {
                for (int i = 0; i < record.Multiple.Count; i++)
                {
                    _factory.RemoveData(record.Multiple[i]);
                }
            }
        }

        //== 프리팹에서 T 를 꺼내 Factory 에 넣고 등록한 데이터를 돌려줍니다. 같은 ID 가 이미 있으면 InsertNewData 가 조용히 무시하므로 먼저 확인합니다.
        private bool TryInsert(GameObject prefab, string source, out T data)
        {
            data = prefab.GetComponent<T>();
            if (data == null)
            {
                Log.Error($"[FactoryLoader<{typeof(T).Name}>] '{source}' 의 프리팹 '{prefab.name}' 에 {typeof(T).Name} 컴포넌트가 없습니다.", LogColor.Red);
                return false;
            }

            if (string.IsNullOrEmpty(data.ID))
            {
                Log.Error($"[FactoryLoader<{typeof(T).Name}>] '{source}' 의 프리팹 '{prefab.name}' 의 ID 가 비어 있습니다.", LogColor.Red);
                return false;
            }

            if (_factory.IsExist(data.ID))
            {
                Log.Warning($"[FactoryLoader<{typeof(T).Name}>] Factory 에 ID '{data.ID}' 가 이미 있어 '{source}' 의 '{prefab.name}' 을 등록하지 않습니다.", LogColor.Yellow);
                return false;
            }

            _factory.InsertNewData(data);
            return true;
        }

        #endregion
    }
}
