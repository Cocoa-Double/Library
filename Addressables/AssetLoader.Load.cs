using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    public partial class AssetLoader/*.Load*/
    {
        #region Public API - Load

        /// <summary>
        /// 에셋 하나를 비동기로 로드합니다. 이미 로드됐거나 로드 중이면 그 결과를 함께 씁니다.
        /// 성공하면 참조가 1 늘어나므로 사용 후 <see cref="Release{T}(string)"/> 를 호출해야 합니다.
        /// </summary>
        /// <returns>로드한 에셋. 실패하면 null 이며 이때는 Release 하지 않습니다.</returns>
        /// <exception cref="OperationCanceledException">취소되었을 때. 참조는 남지 않습니다.</exception>
        public UniTask<T> LoadAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : Object
        {
            //== 이미 로드된 항목은 비동기 상태 머신을 거치지 않고 바로 돌려줍니다. 캐시 히트가 가장 흔한 경로입니다.
            if (!string.IsNullOrEmpty(key)
                && !cancellationToken.IsCancellationRequested
                && _entryByKey.TryGetValue(new AssetCacheKey(key, typeof(T)), out AssetEntry entry)
                && entry.State == EntryState.Loaded)
            {
                entry.RefCount++;
                return UniTask.FromResult(entry.Asset as T);
            }

            return LoadWaitingAsync<T>(key, cancellationToken);
        }

        /// <summary>
        /// 라벨에 속한 에셋을 모두 로드합니다. 라벨 단위로 참조를 세므로 사용 후 <see cref="ReleaseByLabel{T}(string)"/> 를 호출해야 합니다.
        /// </summary>
        /// <param name="label">Addressables 라벨.</param>
        /// <param name="cancellationToken">취소 토큰.</param>
        /// <returns>로드한 에셋 목록. 캐시와 공유하는 목록이라 수정하면 안 됩니다. 실패하면 null 입니다.</returns>
        public async UniTask<IReadOnlyList<T>> LoadByLabelAsync<T>(string label, CancellationToken cancellationToken = default)
            where T : Object
        {
            ValidateKey(label, nameof(label));
            cancellationToken.ThrowIfCancellationRequested();

            AssetEntry entry = AcquireEntry(AssetCacheKey.ForLabel<T>(label), out bool created);
            if (created)
            {
                entry.LoadCompletion = new UniTaskCompletionSource();
                RunLabelLoadAsync<T>(entry).Forget();
            }

            if (!await WaitEntryAsync(entry, cancellationToken))
            {
                return null;
            }

            return entry.Asset as IReadOnlyList<T>;
        }

        /// <summary>
        /// 여러 키를 병렬로 로드합니다. 각 키는 독립된 참조로 관리됩니다.
        /// 일부가 실패해도 나머지는 계속 진행하며, 실패한 자리는 null 입니다.
        /// </summary>
        /// <returns>keys 순서대로의 결과. null 이 아닌 항목만 Release 해야 합니다.</returns>
        /// <exception cref="OperationCanceledException">취소되었을 때. 이미 성공한 항목도 모두 해제한 뒤 던지므로 참조는 남지 않습니다.</exception>
        public async UniTask<T[]> LoadMultipleAsync<T>(
            IEnumerable<string> keys,
            CancellationToken cancellationToken = default)
            where T : Object
        {
            if (keys == null)
            {
                throw new ArgumentNullException(nameof(keys));
            }

            cancellationToken.ThrowIfCancellationRequested();

            IList<string> keyList = keys as IList<string> ?? new List<string>(keys);
            UniTask<AssetEntry>[] tasks = new UniTask<AssetEntry>[keyList.Count];
            for (int i = 0; i < tasks.Length; i++)
            {
                tasks[i] = AcquireLoadedOrNullAsync<T>(keyList[i], cancellationToken);
            }

            //== 개별 작업이 예외를 던지지 않게 감쌌으므로 WhenAll 은 모든 작업이 끝날 때까지 기다립니다.
            //== 하나의 예외로 WhenAll 이 먼저 끝나면, 뒤늦게 성공한 항목의 참조를 아무도 해제하지 못합니다.
            AssetEntry[] entries = await UniTask.WhenAll(tasks);

            if (cancellationToken.IsCancellationRequested)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i] != null)
                    {
                        ReleaseEntry(entries[i]);
                    }
                }

                throw new OperationCanceledException(cancellationToken);
            }

            T[] results = new T[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                results[i] = entries[i] != null ? entries[i].Asset as T : null;
            }

            return results;
        }

        /// <summary>
        /// 컨테이너 에셋 하나를 로드한 뒤 그 안의 항목을 하나씩 콜백으로 넘깁니다.
        /// batchSize 개마다 한 프레임 쉬어 항목이 많아도 프레임이 끊기지 않게 합니다. 마스터 테이블 같은 컨테이너를 처리할 때 씁니다.
        /// </summary>
        /// <typeparam name="TContainer">컨테이너 에셋 타입.</typeparam>
        /// <typeparam name="TItem">컨테이너 안의 항목 타입.</typeparam>
        /// <param name="key">컨테이너의 Addressables 키.</param>
        /// <param name="itemSelector">컨테이너에서 항목 목록을 꺼내는 함수.</param>
        /// <param name="onItemProcessed">항목마다 호출되는 콜백.</param>
        /// <param name="batchSize">몇 개 처리할 때마다 한 프레임 쉴지.</param>
        /// <param name="cancellationToken">취소 토큰.</param>
        /// <returns>컨테이너. 실패하면 null 입니다. 성공하면 컨테이너 키로 Release 해야 합니다.</returns>
        /// <remarks>처리 도중 취소되거나 콜백이 예외를 던지면 컨테이너 참조를 해제한 뒤 예외를 그대로 던집니다.</remarks>
        public async UniTask<TContainer> LoadBatchAsync<TContainer, TItem>(
            string key,
            Func<TContainer, IReadOnlyList<TItem>> itemSelector,
            Action<TItem> onItemProcessed,
            int batchSize = 100,
            CancellationToken cancellationToken = default)
            where TContainer : Object
        {
            if (itemSelector == null)
            {
                throw new ArgumentNullException(nameof(itemSelector));
            }

            if (onItemProcessed == null)
            {
                throw new ArgumentNullException(nameof(onItemProcessed));
            }

            if (batchSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(batchSize), "batchSize 는 1 이상이어야 합니다.");
            }

            AssetEntry entry = await AcquireLoadedAsync<TContainer>(key, cancellationToken);
            if (entry == null)
            {
                return null;
            }

            TContainer container = entry.Asset as TContainer;

            try
            {
                IReadOnlyList<TItem> items = itemSelector(container);
                if (items != null)
                {
                    int count = items.Count;
                    for (int i = 0; i < count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        onItemProcessed(items[i]);

                        //== 마지막 항목 뒤에는 쉬지 않습니다. 쉴 이유 없이 한 프레임이 늦어집니다.
                        if ((i + 1) % batchSize == 0 && i + 1 < count)
                        {
                            await UniTask.Yield(cancellationToken);
                        }
                    }
                }
            }
            catch
            {
                //== 호출자는 예외를 받으면 컨테이너를 손에 넣지 못했으므로 Release 할 수 없습니다. 여기서 대신 해제합니다.
                //== 해제는 메인 스레드에서만 해야 하므로 먼저 돌아옵니다. 이미 메인 스레드면 바로 이어집니다.
                await UniTask.SwitchToMainThread();
                ReleaseEntry(entry);
                throw;
            }

            return container;
        }

        /// <summary>
        /// 주 키로 로드하고, 실패하면 대체 키로 로드합니다. 라이브 운영 중 에셋 누락에 대비할 때 씁니다.
        /// </summary>
        /// <returns>로드한 에셋과 실제로 로드된 키. 반환된 Key 로 Release 해야 합니다. 둘 다 실패하면 (null, null) 입니다.</returns>
        /// <remarks>취소는 대체 로드로 넘어가지 않고 그대로 던집니다.</remarks>
        public async UniTask<(T Asset, string Key)> LoadWithFallbackAsync<T>(
            string primaryKey,
            string fallbackKey,
            CancellationToken cancellationToken = default)
            where T : Object
        {
            ValidateKey(primaryKey, nameof(primaryKey));
            ValidateKey(fallbackKey, nameof(fallbackKey));

            T asset = await LoadAsync<T>(primaryKey, cancellationToken);
            if (asset != null)
            {
                return (asset, primaryKey);
            }

            Log.Warning($"[AssetLoader] '{primaryKey}' 로드에 실패해 대체 키 '{fallbackKey}' 로 다시 시도합니다.");

            asset = await LoadAsync<T>(fallbackKey, cancellationToken);
            if (asset != null)
            {
                return (asset, fallbackKey);
            }

            return (null, null);
        }

        /// <summary>
        /// owner 의 수명에 묶어 로드합니다. owner 가 파괴되면 자동으로 Release 되므로 직접 Release 하면 안 됩니다.
        /// owner 가 로드 도중 파괴되면 취소로 처리됩니다.
        /// </summary>
        /// <remarks>풀링되어 파괴되지 않는 오브젝트나 오래 상주하는 에셋에는 맞지 않습니다. LoadAsync 와 명시적 Release 를 쓰세요.</remarks>
        public async UniTask<T> LoadForAsync<T>(
            MonoBehaviour owner,
            string key,
            CancellationToken cancellationToken = default)
            where T : Object
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            CancellationToken ownerToken = owner.GetCancellationTokenOnDestroy();
            AssetEntry entry;

            //== 외부 토큰이 없으면 연결용 CancellationTokenSource 를 만들지 않습니다.
            if (cancellationToken.CanBeCanceled)
            {
                using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ownerToken, cancellationToken))
                {
                    entry = await AcquireLoadedAsync<T>(key, linked.Token);
                }
            }
            else
            {
                entry = await AcquireLoadedAsync<T>(key, ownerToken);
            }

            if (entry == null)
            {
                return null;
            }

            //== 키가 아니라 항목에 묶어 해제합니다. 그 사이 ReleaseAll 로 항목이 바뀌었다면 새 항목의 참조를 건드리지 않습니다.
            //== 이미 파괴됐다면 Register 가 즉시 콜백을 호출해 참조를 돌려주므로, 그때 entry.Asset 은 null 이 되어 null 을 반환합니다.
            ownerToken.Register(_releaseEntryOnCancel, entry);

            return entry.Asset as T;
        }

        /// <summary>
        /// 에셋을 미리 로드해 캐시에 올려 둡니다. 결과는 돌려주지 않습니다.
        /// 성공했다면 나중에 같은 키로 Release 해야 메모리에서 내려갑니다.
        /// </summary>
        /// <returns>로드 성공 여부.</returns>
        public async UniTask<bool> PreloadAsync<T>(string key, CancellationToken cancellationToken = default)
            where T : Object
        {
            AssetEntry entry = await AcquireLoadedAsync<T>(key, cancellationToken);
            return entry != null;
        }

        #endregion

        #region Public API - Instantiate

        /// <summary>
        /// 프리팹을 로드해 인스턴스를 만듭니다. 프리팹은 캐시에 남으므로 인스턴스를 모두 정리한 뒤 Release{GameObject}(key) 를 호출해야 합니다.
        /// </summary>
        /// <returns>만든 인스턴스. 실패하면 null 이며 이때는 Release 하지 않습니다.</returns>
        public async UniTask<GameObject> InstantiateAsync(
            string key,
            Transform parent = null,
            CancellationToken cancellationToken = default)
        {
            (GameObject Instance, AssetEntry Entry) result = await InstantiateCoreAsync(key, parent, false, Vector3.zero, Quaternion.identity, cancellationToken);
            return result.Instance;
        }

        /// <summary>
        /// 위치와 회전을 지정해 프리팹 인스턴스를 만듭니다. 위치와 회전을 Instantiate 에 바로 넘기므로 Awake 와 OnEnable 이 지정한 위치에서 불립니다.
        /// 해제 규칙은 다른 오버로드와 같습니다.
        /// </summary>
        public async UniTask<GameObject> InstantiateAsync(
            string key,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null,
            CancellationToken cancellationToken = default)
        {
            (GameObject Instance, AssetEntry Entry) result = await InstantiateCoreAsync(key, parent, true, position, rotation, cancellationToken);
            return result.Instance;
        }

        /// <summary>
        /// 프리팹 인스턴스를 만들고 지정한 컴포넌트를 돌려줍니다.
        /// 컴포넌트가 없으면 인스턴스를 파괴하고 프리팹 참조도 해제한 뒤 null 을 돌려줍니다.
        /// </summary>
        public async UniTask<TComponent> InstantiateAsync<TComponent>(
            string key,
            Transform parent = null,
            CancellationToken cancellationToken = default)
            where TComponent : Component
        {
            (GameObject Instance, AssetEntry Entry) result = await InstantiateCoreAsync(key, parent, false, Vector3.zero, Quaternion.identity, cancellationToken);
            GameObject instance = result.Instance;
            if (instance == null)
            {
                return null;
            }

            TComponent component = instance.GetComponent<TComponent>();
            if (component == null)
            {
                Log.Error($"[AssetLoader] 프리팹 '{key}' 에 {typeof(TComponent).Name} 컴포넌트가 없습니다.");
                Object.Destroy(instance);

                //== null 을 받은 호출자는 Release 하지 않으므로 여기서 프리팹 참조를 돌려줍니다.
                ReleaseEntry(result.Entry);
                return null;
            }

            return component;
        }

        #endregion
    }
}
