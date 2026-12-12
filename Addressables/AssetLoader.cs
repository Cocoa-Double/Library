using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    /// <summary>
    /// Addressables 로드를 참조 카운트로 관리하는 로더입니다.
    /// 같은 에셋을 여러 곳에서 요청해도 핸들은 하나만 만들고, 마지막 참조가 해제될 때 실제로 언로드합니다.
    /// 인스턴스 기반이며 전역으로 쓸 수 있는 <see cref="Default"/> 를 함께 제공합니다.
    /// </summary>
    /// <remarks>
    /// Load 계열 메서드의 계약은 다음과 같습니다.
    /// 성공하면 참조가 1 늘고 에셋을 돌려줍니다. 사용이 끝나면 같은 키로 Release 를 한 번 호출해야 합니다.
    /// 실패하면 null 을 돌려주며 참조는 남지 않습니다. 실패 원인은 이 로더가 에러 로그와 <see cref="AssetLoadFailed"/> 로 알립니다.
    /// 취소되면 OperationCanceledException 을 던지며 참조는 남지 않습니다. 진행 중이던 로드는 다른 요청자가 남아 있으면 계속됩니다.
    /// <para>
    /// 같은 키를 동시에 요청하면 첫 요청이 만든 로드 하나를 모두가 기다립니다. 한 요청자가 취소해도 다른 요청자의 로드는 끊기지 않습니다.
    /// 로드 중에 참조가 0 이 되면 핸들 반납을 로드 완료 시점으로 미룹니다. 진행 중인 핸들을 바로 반납하지 않기 위해서입니다.
    /// </para>
    /// <para>
    /// <see cref="ReleaseAll"/> 은 <see cref="Generation"/> 을 1 올립니다. 참조를 오래 들고 있는 쪽은 로드 직후의 Generation 을 함께 기억했다가
    /// <see cref="Release(AssetCacheKey, int)"/> 로 해제하세요. ReleaseAll 이전에 받은 참조가 같은 키로 새로 로드된 항목의 참조를 줄이지 않습니다.
    /// 로드가 성공해 결과를 받은 시점의 Generation 은 그 참조가 속한 세대와 같습니다.
    /// </para>
    /// <para>
    /// 스레드 계약: Addressables API 가 메인 스레드 전용이므로 모든 공개 메서드는 메인 스레드에서 호출해야 하며, 내부에 락을 두지 않습니다.
    /// CancellationToken 은 다른 스레드에서 취소되어도 됩니다. 그때 참조 정리는 메인 스레드로 넘어간 뒤에 하고, 취소 예외도 메인 스레드에서 전달됩니다.
    /// </para>
    /// </remarks>
    public class AssetLoader
    {
        #region Nested Types

        private enum EntryState
        {
            //== Addressables 핸들이 아직 끝나지 않았습니다.
            Loading,

            //== 로드가 끝나 Asset 을 쓸 수 있습니다.
            Loaded,

            //== 로드가 실패했습니다. 이 상태가 되면 즉시 캐시에서 빠집니다.
            Failed
        }

        private sealed class AssetEntry
        {
            public AssetLoader Owner;
            public AssetCacheKey Key;
            public AsyncOperationHandle Handle;
            public EntryState State;
            public int RefCount;

            //== 항목이 만들어진 세대. ReleaseAll 이 세대를 올리므로 같은 키라도 세대가 다르면 다른 항목입니다.
            public int Generation;

            //== 로드 완료 신호. UniTaskCompletionSource 는 완료 전에도 여러 요청자가 함께 await 할 수 있습니다.
            //== (Preserve 는 완료 전에 두 번째 await 가 붙으면 InvalidOperationException 이 나므로 쓰지 않습니다.)
            public UniTaskCompletionSource LoadCompletion;

            //== 단일 로드는 T, 라벨 로드는 IReadOnlyList{T} 입니다.
            public object Asset;
            public DateTime LoadedAt;

            //== 캐시에서 빠졌는지 여부. 빠진 항목에 대한 늦은 해제 요청이 같은 키의 새 항목을 건드리지 않게 합니다.
            public bool IsRemoved;

            //== Addressables.Release 를 이미 호출했는지 여부. 핸들을 두 번 반납하지 않게 합니다.
            public bool IsHandleReleased;
        }

        #endregion

        #region Static

        private static AssetLoader _default;

        //== owner 파괴 토큰에 거는 해제 콜백. 항목을 state 로 받아 등록마다 클로저를 만들지 않습니다.
        private static readonly Action<object> _releaseEntryOnCancel = ReleaseEntryOnCancel;

        /// <summary>라이브러리가 제공하는 공용 인스턴스입니다. 첫 접근 시 만들어집니다.</summary>
        public static AssetLoader Default
        {
            get { return _default ?? (_default = new AssetLoader()); }
        }

        #endregion

        #region Fields

        private readonly Dictionary<AssetCacheKey, AssetEntry> _entryByKey = new Dictionary<AssetCacheKey, AssetEntry>();
        private int _generation;

        //== 이벤트 구독자와 그 호출 목록 캐시. 구독이 바뀔 때만 목록을 다시 만들어, 로드와 해제마다 배열을 할당하지 않습니다.
        //== 캐시한 배열은 고치지 않고 버리므로, 알리는 도중 구독이 바뀌어도 그 순회는 알리기 시작할 때의 목록으로 끝납니다.
        private Action<AssetCacheKey, object> _assetLoaded;
        private Delegate[] _assetLoadedList;
        private Action<AssetCacheKey> _assetReleased;
        private Delegate[] _assetReleasedList;
        private Action<AssetCacheKey, Exception> _assetLoadFailed;
        private Delegate[] _assetLoadFailedList;

        #endregion

        #region Events

        /// <summary>에셋이 처음 로드되어 캐시에 들어갔을 때 발생합니다. (key, asset) 라벨 로드는 asset 이 IReadOnlyList{T} 입니다.</summary>
        public event Action<AssetCacheKey, object> AssetLoaded
        {
            add
            {
                _assetLoaded += value;
                _assetLoadedList = null;
            }
            remove
            {
                _assetLoaded -= value;
                _assetLoadedList = null;
            }
        }

        /// <summary>참조가 모두 해제되어 핸들을 반납하고 캐시에서 빠졌을 때 발생합니다.</summary>
        public event Action<AssetCacheKey> AssetReleased
        {
            add
            {
                _assetReleased += value;
                _assetReleasedList = null;
            }
            remove
            {
                _assetReleased -= value;
                _assetReleasedList = null;
            }
        }

        /// <summary>로드가 실패했을 때 발생합니다. (key, exception)</summary>
        public event Action<AssetCacheKey, Exception> AssetLoadFailed
        {
            add
            {
                _assetLoadFailed += value;
                _assetLoadFailedList = null;
            }
            remove
            {
                _assetLoadFailed -= value;
                _assetLoadFailedList = null;
            }
        }

        #endregion

        #region Properties

        /// <summary>현재 세대. <see cref="ReleaseAll"/> 때마다 1 오릅니다.</summary>
        public int Generation
        {
            get { return _generation; }
        }

        /// <summary>캐시에 있는 항목 수 (로드 중 포함).</summary>
        public int CachedCount
        {
            get { return _entryByKey.Count; }
        }

        /// <summary>아직 로드가 끝나지 않은 항목 수.</summary>
        public int LoadingCount
        {
            get
            {
                int count = 0;
                foreach (AssetEntry entry in _entryByKey.Values)
                {
                    if (entry.State == EntryState.Loading)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        /// <summary>모든 항목의 참조 카운트 합계. 디버깅 지표입니다.</summary>
        public int TotalRefCount
        {
            get
            {
                int total = 0;
                foreach (AssetEntry entry in _entryByKey.Values)
                {
                    total += entry.RefCount;
                }

                return total;
            }
        }

        #endregion

        #region Initialization

        //== 도메인 리로드를 끈 상태로 플레이를 다시 시작하면 이전 실행의 캐시가 그대로 남습니다.
        //== 그 안의 핸들은 이전 실행의 Addressables 가 만든 것이라 다음 실행에서 반납하면 안 되므로, 반납하지 않고 인스턴스만 버립니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _default = null;
        }

        #endregion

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

            Log.Warning($"[AssetLoader] '{primaryKey}' 로드에 실패해 대체 키 '{fallbackKey}' 로 다시 시도합니다.", LogColor.Yellow);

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
                Log.Error($"[AssetLoader] 프리팹 '{key}' 에 {typeof(TComponent).Name} 컴포넌트가 없습니다.", LogColor.Red);
                Object.Destroy(instance);

                //== null 을 받은 호출자는 Release 하지 않으므로 여기서 프리팹 참조를 돌려줍니다.
                ReleaseEntry(result.Entry);
                return null;
            }

            return component;
        }

        #endregion

        #region Public API - Release

        /// <summary>
        /// 참조를 1 줄입니다. 0 이 되면 핸들을 반납하고 캐시에서 뺍니다.
        /// </summary>
        /// <returns>캐시에 있어 참조를 줄였으면 true. 없는 키면 false 입니다.</returns>
        public bool Release<T>(string key) where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            return Release(AssetCacheKey.ForAsset<T>(key));
        }

        /// <summary>라벨 단위 참조를 1 줄입니다.</summary>
        public bool ReleaseByLabel<T>(string label) where T : Object
        {
            if (string.IsNullOrEmpty(label))
            {
                return false;
            }

            return Release(AssetCacheKey.ForLabel<T>(label));
        }

        /// <summary>
        /// 캐시 키로 참조를 1 줄입니다. 타입을 컴파일 타임에 모르는 쪽에서 씁니다.
        /// </summary>
        public bool Release(AssetCacheKey key)
        {
            if (key.IsEmpty)
            {
                return false;
            }

            if (!_entryByKey.TryGetValue(key, out AssetEntry entry))
            {
                //== 대부분 Release 를 두 번 부른 경우입니다. 그대로 두면 다른 곳이 들고 있는 참조를 줄이게 되므로 알립니다.
                Log.Warning($"[AssetLoader] 캐시에 없는 '{key}' 를 해제하려 했습니다. Release 가 중복 호출됐는지 확인하세요.", LogColor.Yellow);
                return false;
            }

            return ReleaseEntry(entry);
        }

        /// <summary>
        /// 세대를 확인하고 참조를 1 줄입니다. generation 이 현재 <see cref="Generation"/> 과 다르면 그 참조는 ReleaseAll 로 이미 정리된 것이므로 아무것도 하지 않습니다.
        /// </summary>
        /// <param name="key">캐시 키.</param>
        /// <param name="generation">참조를 받았을 때의 Generation.</param>
        /// <returns>참조를 줄였으면 true. 세대가 다르거나 캐시에 없으면 false 입니다.</returns>
        public bool Release(AssetCacheKey key, int generation)
        {
            if (generation != _generation)
            {
                return false;
            }

            return Release(key);
        }

        /// <summary>
        /// 참조 카운트를 무시하고 캐시된 모든 핸들을 반납한 뒤 <see cref="Generation"/> 을 1 올립니다. 씬 전환이나 종료 때 일괄 정리용입니다.
        /// </summary>
        /// <remarks>
        /// 로드 중인 항목은 완료되는 즉시 반납되며, 그 로드를 기다리던 요청자는 null 을 받습니다.
        /// 이후 세대 없이 들어오는 Release 는 같은 키로 새로 로드된 항목이 있으면 그 참조를 줄입니다. 이를 막으려면 Release(AssetCacheKey, int) 를 쓰세요.
        /// </remarks>
        public void ReleaseAll()
        {
            _generation++;

            //== 지역 배열로 옮긴 뒤 딕셔너리를 비웁니다. AssetReleased 구독자가 다시 로드하거나 ReleaseAll 을 불러도 순회가 깨지지 않습니다.
            AssetEntry[] entries = new AssetEntry[_entryByKey.Count];
            _entryByKey.Values.CopyTo(entries, 0);
            _entryByKey.Clear();

            for (int i = 0; i < entries.Length; i++)
            {
                AssetEntry entry = entries[i];
                entry.IsRemoved = true;
                entry.RefCount = 0;

                //== 로드 중인 핸들은 완료 처리에서 반납합니다.
                if (entry.State == EntryState.Loaded)
                {
                    ReleaseHandle(entry);
                }
            }

            //== 핸들 반납을 모두 끝낸 뒤 이벤트를 발생시켜, 구독자가 다시 로드해도 정리 중인 상태와 섞이지 않게 합니다.
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].State == EntryState.Loaded)
                {
                    RaiseReleased(entries[i].Key);
                }
            }
        }

        #endregion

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

        #region Private Helpers - Acquire

        private static void ValidateKey(string key, string paramName)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("키가 비어 있습니다.", paramName);
            }
        }

        //== 항목을 얻고 참조를 1 늘립니다. 없으면 로드 중 상태로 새로 만듭니다.
        private AssetEntry AcquireEntry(AssetCacheKey key, out bool created)
        {
            if (_entryByKey.TryGetValue(key, out AssetEntry entry))
            {
                entry.RefCount++;
                created = false;
                return entry;
            }

            entry = new AssetEntry
            {
                Owner = this,
                Key = key,
                State = EntryState.Loading,
                RefCount = 1,
                Generation = _generation
            };
            _entryByKey.Add(key, entry);
            created = true;
            return entry;
        }

        //== LoadAsync 의 캐시 히트가 아닌 경로입니다. 로드 중인 항목을 기다리거나 새로 로드합니다.
        private async UniTask<T> LoadWaitingAsync<T>(string key, CancellationToken cancellationToken)
            where T : Object
        {
            AssetEntry entry = await AcquireLoadedAsync<T>(key, cancellationToken);
            return entry != null ? entry.Asset as T : null;
        }

        //== 단일 에셋을 로드해 참조를 잡은 항목을 돌려줍니다. 실패하면 참조 없이 null 입니다.
        private async UniTask<AssetEntry> AcquireLoadedAsync<T>(string key, CancellationToken cancellationToken)
            where T : Object
        {
            ValidateKey(key, nameof(key));
            cancellationToken.ThrowIfCancellationRequested();

            AssetEntry entry = AcquireEntry(AssetCacheKey.ForAsset<T>(key), out bool created);
            if (created)
            {
                //== 로드 자체에는 요청자의 토큰을 넘기지 않습니다. 첫 요청자가 취소해도 같은 키를 기다리는 다른 요청자는 계속 받아야 합니다.
                entry.LoadCompletion = new UniTaskCompletionSource();
                RunLoadAsync<T>(entry).Forget();
            }

            return await WaitEntryAsync(entry, cancellationToken) ? entry : null;
        }

        //== LoadMultipleAsync 용. 예외 대신 null 을 돌려줘 WhenAll 이 모든 작업을 끝까지 기다리게 합니다.
        private async UniTask<AssetEntry> AcquireLoadedOrNullAsync<T>(string key, CancellationToken cancellationToken)
            where T : Object
        {
            try
            {
                return await AcquireLoadedAsync<T>(key, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                //== 취소 여부는 LoadMultipleAsync 가 WhenAll 뒤에 한 번에 확인하고, 그때 성공한 항목까지 정리합니다.
                return null;
            }
            catch (Exception e)
            {
                Log.Error($"[AssetLoader] '{key}' 로드 요청이 실패했습니다: {e.Message}", LogColor.Red);
                return null;
            }
        }

        //== 로드 완료를 기다립니다. 성공해서 참조가 유효하면 true, 실패했거나 ReleaseAll 로 무효가 됐으면 false 입니다.
        private async UniTask<bool> WaitEntryAsync(AssetEntry entry, CancellationToken cancellationToken)
        {
            if (entry.State == EntryState.Loading)
            {
                try
                {
                    //== 취소되면 이 요청자만 빠지고 공유 로드는 계속됩니다.
                    await entry.LoadCompletion.Task.AttachExternalCancellation(cancellationToken);
                }
                catch
                {
                    //== 토큰이 다른 스레드에서 취소되면 이 catch 도 그 스레드에서 실행됩니다.
                    //== 캐시는 메인 스레드 전용이므로 메인 스레드로 돌아온 뒤 참조를 돌려주고, 예외도 메인 스레드에서 전달합니다.
                    await UniTask.SwitchToMainThread();
                    ReleaseEntry(entry);
                    throw;
                }
            }

            return entry.State == EntryState.Loaded && !entry.IsRemoved;
        }

        private async UniTask<(GameObject Instance, AssetEntry Entry)> InstantiateCoreAsync(
            string key,
            Transform parent,
            bool usePose,
            Vector3 position,
            Quaternion rotation,
            CancellationToken cancellationToken)
        {
            AssetEntry entry = await AcquireLoadedAsync<GameObject>(key, cancellationToken);
            if (entry == null)
            {
                return (null, null);
            }

            //== 로드는 끝났어도 그 사이 취소됐다면 인스턴스를 만들지 않습니다.
            if (cancellationToken.IsCancellationRequested)
            {
                ReleaseEntry(entry);
                throw new OperationCanceledException(cancellationToken);
            }

            //== 로드를 기다리는 동안 부모가 파괴됐으면 SetParent 에서 예외가 납니다. 참조 연산자가 아닌 Unity 의 == 로 파괴 여부를 봅니다.
            if (!ReferenceEquals(parent, null) && parent == null)
            {
                Log.Warning($"[AssetLoader] '{key}' 를 로드하는 동안 부모가 파괴되어 인스턴스를 만들지 않습니다.", LogColor.Yellow);
                ReleaseEntry(entry);
                return (null, null);
            }

            GameObject prefab = entry.Asset as GameObject;
            try
            {
                GameObject instance = usePose
                    ? Object.Instantiate(prefab, position, rotation, parent)
                    : Object.Instantiate(prefab, parent);
                return (instance, entry);
            }
            catch
            {
                ReleaseEntry(entry);
                throw;
            }
        }

        #endregion

        #region Private Helpers - Load

        private async UniTaskVoid RunLoadAsync<T>(AssetEntry entry) where T : Object
        {
            object result = null;
            Exception error = null;

            try
            {
                AsyncOperationHandle<T> handle = Addressables.LoadAssetAsync<T>(entry.Key.Address);
                entry.Handle = handle;
                result = await handle.ToUniTask();
            }
            catch (Exception e)
            {
                error = e;
            }

            try
            {
                CompleteLoad(entry, result, error);
            }
            finally
            {
                //== 상태를 정한 뒤에 알립니다. 기다리던 요청자는 깨어나자마자 State 를 읽습니다.
                entry.LoadCompletion.TrySetResult();
            }
        }

        private async UniTaskVoid RunLabelLoadAsync<T>(AssetEntry entry) where T : Object
        {
            object result = null;
            Exception error = null;

            try
            {
                AsyncOperationHandle<IList<T>> handle = Addressables.LoadAssetsAsync<T>((object)entry.Key.Address, null, true);
                entry.Handle = handle;
                IList<T> list = await handle.ToUniTask();

                //== 캐시와 공유하는 목록이라 읽기 전용으로 내보냅니다. Addressables 는 보통 List 를 돌려주므로 복사 없이 그대로 씁니다.
                if (list != null)
                {
                    result = list as IReadOnlyList<T> ?? new List<T>(list);
                }
            }
            catch (Exception e)
            {
                error = e;
            }

            try
            {
                CompleteLoad(entry, result, error);
            }
            finally
            {
                entry.LoadCompletion.TrySetResult();
            }
        }

        private void CompleteLoad(AssetEntry entry, object result, Exception error)
        {
            bool succeeded = error == null
                && result != null
                && entry.Handle.IsValid()
                && entry.Handle.Status == AsyncOperationStatus.Succeeded;

            if (!succeeded)
            {
                entry.State = EntryState.Failed;

                //== 상태는 핸들을 반납하기 전에 읽어야 합니다. 반납 후에는 핸들이 무효가 됩니다.
                Exception exception = error ?? new InvalidOperationException(
                    $"로드 실패: {entry.Key} (Status: {(entry.Handle.IsValid() ? entry.Handle.Status.ToString() : "Invalid")})");

                //== 실패한 핸들도 반납해야 합니다. 남겨 두면 의존 번들과 실패한 작업이 메모리에 남습니다.
                ReleaseHandle(entry);
                RemoveEntry(entry);

                //== 실패 로그는 여기서 한 번만 남깁니다. 상위 계층(ResourceHandler, AssetGroupManager, 브리지)은 같은 실패를 다시 기록하지 않습니다.
                Log.Error($"[AssetLoader] '{entry.Key}' 로드 실패: {exception.Message}", LogColor.Red);
                RaiseLoadFailed(entry.Key, exception);
                return;
            }

            entry.Asset = result;
            entry.LoadedAt = DateTime.UtcNow;
            entry.State = EntryState.Loaded;

            //== 로드 중에 ReleaseAll 이 불렸습니다. 캐시에서는 이미 빠졌으므로 핸들만 반납합니다.
            if (entry.IsRemoved)
            {
                ReleaseHandle(entry);
                return;
            }

            //== 로드 중에 모든 요청자가 취소하거나 Release 했습니다. 미뤄 둔 반납을 여기서 합니다.
            if (entry.RefCount <= 0)
            {
                RemoveEntry(entry);
                ReleaseHandle(entry);
                return;
            }

            RaiseLoaded(entry.Key, result);
        }

        #endregion

        #region Private Helpers - Release

        //== owner 파괴 토큰의 콜백. 파괴 토큰은 보통 메인 스레드에서 취소되지만, 아니라면 메인 스레드로 넘겨서 해제합니다.
        private static void ReleaseEntryOnCancel(object state)
        {
            AssetEntry entry = (AssetEntry)state;
            if (PlayerLoopHelper.IsMainThread)
            {
                entry.Owner.ReleaseEntry(entry);
                return;
            }

            UniTask.Post(() => entry.Owner.ReleaseEntry(entry));
        }

        private bool ReleaseEntry(AssetEntry entry)
        {
            if (entry == null || entry.IsRemoved)
            {
                return false;
            }

            if (entry.RefCount <= 0)
            {
                Log.Warning($"[AssetLoader] '{entry.Key}' 의 참조가 이미 0 입니다. Release 가 중복 호출됐는지 확인하세요.", LogColor.Yellow);
                return false;
            }

            entry.RefCount--;
            if (entry.RefCount > 0)
            {
                return true;
            }

            //== 로드 중인 핸들은 바로 반납하지 않고 완료 처리에 맡깁니다. 그 사이 같은 키가 다시 요청되면 이 항목을 그대로 다시 씁니다.
            if (entry.State == EntryState.Loading)
            {
                return true;
            }

            RemoveEntry(entry);
            ReleaseHandle(entry);
            RaiseReleased(entry.Key);
            return true;
        }

        private void RemoveEntry(AssetEntry entry)
        {
            if (entry.IsRemoved)
            {
                return;
            }

            entry.IsRemoved = true;

            //== 같은 키로 다른 항목이 들어와 있을 수 있으므로 자신일 때만 뺍니다.
            if (_entryByKey.TryGetValue(entry.Key, out AssetEntry current) && current == entry)
            {
                _entryByKey.Remove(entry.Key);
            }
        }

        private static void ReleaseHandle(AssetEntry entry)
        {
            if (entry.IsHandleReleased)
            {
                return;
            }

            entry.IsHandleReleased = true;
            entry.Asset = null;

            if (!entry.Handle.IsValid())
            {
                return;
            }

            try
            {
                Addressables.Release(entry.Handle);
            }
            catch (Exception e)
            {
                Log.Error($"[AssetLoader] '{entry.Key}' 핸들 반납 실패: {e.Message}", LogColor.Red);
            }
        }

        #endregion

        #region Private Helpers - Events

        //== 구독자가 없으면 null. 캐시가 비어 있으면 지금 구독자로 만들어 둡니다.
        private static Delegate[] GetCachedInvocationList(Delegate handlers, ref Delegate[] cache)
        {
            if (handlers == null)
            {
                return null;
            }

            if (cache == null)
            {
                cache = handlers.GetInvocationList();
            }

            return cache;
        }

        //== 구독자 하나의 예외가 나머지 구독자와 로더 상태 갱신을 막지 않도록 개별로 호출합니다.
        private void RaiseLoaded(AssetCacheKey key, object asset)
        {
            Delegate[] list = GetCachedInvocationList(_assetLoaded, ref _assetLoadedList);
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<AssetCacheKey, object>)list[i]).Invoke(key, asset);
                }
                catch (Exception e)
                {
                    Log.Error($"[AssetLoader] {nameof(AssetLoaded)} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        private void RaiseReleased(AssetCacheKey key)
        {
            Delegate[] list = GetCachedInvocationList(_assetReleased, ref _assetReleasedList);
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<AssetCacheKey>)list[i]).Invoke(key);
                }
                catch (Exception e)
                {
                    Log.Error($"[AssetLoader] {nameof(AssetReleased)} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        private void RaiseLoadFailed(AssetCacheKey key, Exception exception)
        {
            Delegate[] list = GetCachedInvocationList(_assetLoadFailed, ref _assetLoadFailedList);
            if (list == null)
            {
                return;
            }

            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<AssetCacheKey, Exception>)list[i]).Invoke(key, exception);
                }
                catch (Exception e)
                {
                    Log.Error($"[AssetLoader] {nameof(AssetLoadFailed)} 구독자에서 예외 발생: {e}", LogColor.Red);
                }
            }
        }

        #endregion
    }
}
