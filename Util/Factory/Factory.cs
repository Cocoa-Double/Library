using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

using Cocoa.Lib.Collection;
using Cocoa.Lib.Common;

#if COCOALIB_UNITASK
using Task = Cysharp.Threading.Tasks.UniTask;
#else
using Task = System.Threading.Tasks.Task;
#endif

namespace Cocoa.Lib.Util
{
    [System.Serializable]
    public class Factory<T> where T : FactoryObject
    {
        #region Fields

        [SerializeField] private List<T> _innerDatas = new();
        [SerializeField, ReadOnly] private UniDictionary<string, T> _database;

        //== 풀: ID별 등록 항목. 인스턴스는 자기가 나온 항목을 반납 대상으로 기억합니다.
        private Dictionary<string, PoolEntry> _pool;

        //== 자동 파괴 큐 / 설정
        private readonly Queue<GameObject> _destroyQueue = new();
        private int _softLimit;
        private int _hardLimit;
        private int _destroyUnit = 5;
        private bool _isAutoDestroy;
        private bool _destroyRunning;

        #endregion

        #region Nested Types

        //== ID 하나의 등록 단위. 반납 콜백을 항목마다 하나씩 만들어 두므로, 제거된 뒤 돌아온 인스턴스는 새로 등록된 같은 ID 의 풀에 섞이지 않습니다.
        private sealed class PoolEntry
        {
            public readonly Queue<T> Items = new Queue<T>();
            public FactoryObject.OnReturnHandler ReturnHandler;
            public bool IsRemoved;

            //== _database 에 등록된 프리팹과 같은 참조. Create 가 사전을 한 번만 찾도록 함께 들고 있습니다.
            //== _database 에 값을 넣는 곳에서 항상 SetPrefab 으로 맞춰 둡니다.
            public T Prefab;

            //== 생성마다 프리팹 transform 을 네이티브로 읽지 않도록 등록 시점의 localScale 을 기억합니다.
            public Vector3 PrefabLocalScale;
        }

        #endregion

        #region Initialization

        public void ResetToDefault()
        {
            EnsureInitialized();

            //== 이전 항목은 제거 처리합니다. 풀에 있던 인스턴스는 파괴하고, 나가 있던 인스턴스는 반납될 때 파괴됩니다.
            foreach (PoolEntry entry in _pool.Values)
            {
                DisposeEntry(entry);
            }

            _pool.Clear();
            _database.Clear();

            //== 파괴 대기 중이던 인스턴스도 버리지 않고 바로 파괴합니다.
            while (_destroyQueue.Count > 0)
            {
                DestroyObject(_destroyQueue.Dequeue());
            }

            for (int i = 0; i < _innerDatas.Count; i++)
            {
                T fObject = _innerDatas[i];
                if (fObject == null)
                {
                    Log.Error($"[Factory<{typeof(T).Name}>] _innerDatas[{i}] is null", LogColor.Red);
                    continue;
                }

                if (string.IsNullOrEmpty(fObject.ID))
                {
                    Log.Error($"[Factory<{typeof(T).Name}>] _innerDatas[{i}] has empty ID", LogColor.Red);
                    continue;
                }

                if (_database.ContainsKey(fObject.ID))
                {
                    Log.Error($"[Factory<{typeof(T).Name}>] Duplicate ID '{fObject.ID}' at index {i}", LogColor.Red);
                    continue;
                }

                PoolEntry entry = CreateEntry();
                SetPrefab(entry, fObject);
                _pool[fObject.ID] = entry;
                _database[fObject.ID] = fObject;
            }
        }

        private void EnsureInitialized()
        {
            if (_pool == null)
            {
                _pool = new Dictionary<string, PoolEntry>();
            }

            if (_database == null)
            {
                _database = new UniDictionary<string, T>();
            }
        }

        private PoolEntry CreateEntry()
        {
            PoolEntry entry = new PoolEntry();
            entry.ReturnHandler = data => ReturnMethod(entry, data);
            return entry;
        }

        //== 프리팹 참조와 기본 크기를 항목에 기록합니다. _database 에 값을 넣을 때마다 함께 부릅니다.
        private static void SetPrefab(PoolEntry entry, T prefab)
        {
            entry.Prefab = prefab;
            entry.PrefabLocalScale = prefab != null ? prefab.transform.localScale : Vector3.one;
        }

        public void InsertNewData(T data)
        {
            if (data == null || string.IsNullOrEmpty(data.ID))
            {
                Log.Error($"[Factory<{typeof(T).Name}>] InsertNewData: invalid data", LogColor.Red);
                return;
            }

            EnsureInitialized();

            if (!_pool.TryGetValue(data.ID, out PoolEntry entry))
            {
                entry = CreateEntry();
                _pool.Add(data.ID, entry);
                _innerDatas.Add(data);
            }

            if (!_database.TryGetValue(data.ID, out T registered))
            {
                _database.Add(data.ID, data);
                registered = data;
            }

            //== 항목의 프리팹 캐시는 언제나 _database 에 등록된 값과 같아야 합니다.
            SetPrefab(entry, registered);
        }

        /// <summary>
        /// ID 하나의 등록을 지웁니다. 풀에 있던 인스턴스는 파괴합니다.
        /// </summary>
        /// <remarks>
        /// 지금 나가 있는 인스턴스는 건드리지 않습니다. 그 인스턴스가 나중에 Return 하면 풀로 돌아가지 않고 파괴됩니다.
        /// 같은 ID 를 다시 등록해도 이전 인스턴스는 새 풀에 섞이지 않습니다.
        /// 프리팹 에셋을 언로드할 예정이라면 나가 있는 인스턴스를 먼저 회수하세요. 남아 있는 인스턴스는 언로드된 에셋을 참조하게 됩니다.
        /// </remarks>
        /// <returns>등록돼 있던 ID 였으면 true.</returns>
        public bool RemoveData(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            EnsureInitialized();

            bool existed = _database.Remove(id);

            if (_pool.Remove(id, out PoolEntry entry))
            {
                DisposeEntry(entry);
                existed = true;
            }

            for (int i = _innerDatas.Count - 1; i >= 0; i--)
            {
                //== 언로드된 프리팹도 목록에서 빠져야 하므로 참조로 확인합니다.
                T data = _innerDatas[i];
                if (!ReferenceEquals(data, null) && data.ID == id)
                {
                    _innerDatas.RemoveAt(i);
                }
            }

            return existed;
        }

        /// <summary>
        /// data 가 지금 그 ID 로 등록된 바로 그 데이터일 때만 등록을 지웁니다.
        /// 그 사이 같은 ID 가 다른 데이터로 다시 등록됐다면 건드리지 않습니다.
        /// </summary>
        /// <returns>지웠으면 true.</returns>
        public bool RemoveData(T data)
        {
            //== 프리팹 에셋이 이미 언로드됐어도 등록은 지울 수 있어야 하므로 Unity 의 null 비교 대신 참조로 비교합니다.
            if (ReferenceEquals(data, null) || string.IsNullOrEmpty(data.ID))
            {
                return false;
            }

            EnsureInitialized();

            if (!_database.TryGetValue(data.ID, out T registered) || !ReferenceEquals(registered, data))
            {
                return false;
            }

            return RemoveData(data.ID);
        }

        //== 항목을 제거 상태로 바꾸고 풀에 남은 인스턴스를 파괴합니다.
        private static void DisposeEntry(PoolEntry entry)
        {
            entry.IsRemoved = true;

            while (entry.Items.Count > 0)
            {
                T pooled = entry.Items.Dequeue();
                if (pooled != null)
                {
                    DestroyObject(pooled.gameObject);
                }
            }
        }

        #endregion

        #region Preload

        public async Task Preload(string id, int count, int objectsPerYield = 1)
        {
            EnsureInitialized();

            if (!_database.TryGetValue(id, out T prefab))
            {
                Log.Error($"[Factory<{typeof(T).Name}>] Preload: unregistered ID '{id}'", LogColor.Red);
                return;
            }

            if (!_pool.TryGetValue(id, out PoolEntry entry))
            {
                entry = CreateEntry();
                SetPrefab(entry, prefab);
                _pool[id] = entry;
            }

            int yieldEvery = Mathf.Max(1, objectsPerYield);

            for (int i = 0; i < count; i++)
            {
                //== 대기하는 사이 RemoveData 나 ResetToDefault 로 항목이 제거됐으면 멈춥니다.
                if (entry.IsRemoved)
                {
                    return;
                }

                T preparation = Object.Instantiate(prefab);
                preparation.IsReturned = true;
                preparation.gameObject.SetActive(false);
                entry.Items.Enqueue(preparation);

                if ((i + 1) % yieldEvery == 0)
                {
                    await Task.Yield();
                }
            }
        }

        #endregion

        #region EnsureCount

        public virtual void EnsureCount(string id, int needCount, Transform parent,
            List<T> container, System.Action<T> onCreateSuccess)
        {
            EnsureCount<T>(id, needCount, parent, container, onCreateSuccess);
        }

        public virtual void EnsureCount<TItem>(string id, int needCount, Transform parent,
            List<TItem> container, System.Action<TItem> onCreateSuccess)
            where TItem : T
        {
            if (container == null)
            {
                return;
            }

            if (needCount < 0)
            {
                needCount = 0;
            }

            //== 부족하면 채움
            while (container.Count < needCount)
            {
                T instance = Create(id, parent, null);
                if (instance == null)
                {
                    return;
                }

                if (instance is TItem typed)
                {
                    container.Add(typed);
                    onCreateSuccess?.Invoke(typed);
                }
                else
                {
                    Log.Error($"[Factory<{typeof(T).Name}>] EnsureCount: '{id}' is not of type {typeof(TItem).Name}", LogColor.Red);
                    instance.Return();
                    return;
                }
            }

            //== 과잉이면 뒤에서부터 회수
            while (container.Count > needCount)
            {
                int lastIndex = container.Count - 1;
                TItem item = container[lastIndex];
                container.RemoveAt(lastIndex);
                if (item != null)
                {
                    item.Return();
                }
            }
        }

        #endregion

        #region Create / Return

        public virtual T Create(string id, Transform parent = null, object initializeParam = null, System.Action<T> onCreateSuccess = null)
        {
            T fObject = Spawn(id, parent, "Create");
            if (fObject == null)
            {
                return null;
            }

            onCreateSuccess?.Invoke(fObject);
            fObject.Initialize(initializeParam);

            return fObject;
        }

        /// <summary>
        /// 초기화 인자를 제네릭으로 넘기는 Create 입니다.
        /// 인스턴스가 <see cref="IInitialize{TParam}"/> 를 구현하면 박싱 없이 그쪽 Initialize 를 부르고,
        /// 구현하지 않으면 기존처럼 <see cref="FactoryObject.Initialize(object)"/> 로 넘깁니다(이 경우 값 타입은 박싱됩니다).
        /// </summary>
        /// <remarks>Create 를 override 한 파생 클래스의 추가 동작은 이 경로에서 실행되지 않습니다. 필요하면 이 메서드도 함께 override 하세요.</remarks>
        public virtual T CreateWith<TParam>(string id, TParam initializeParam, Transform parent = null, System.Action<T> onCreateSuccess = null)
        {
            T fObject = Spawn(id, parent, "CreateWith");
            if (fObject == null)
            {
                return null;
            }

            onCreateSuccess?.Invoke(fObject);

            if (fObject is IInitialize<TParam> typed)
            {
                typed.Initialize(initializeParam);
            }
            else
            {
                fObject.Initialize(initializeParam);
            }

            return fObject;
        }

        public virtual bool TryCreate(string id, out T result,
            Transform parent = null, object initializeParam = null,
            System.Action<T> onCreateSuccess = null)
        {
            if (!CanCreate(id))
            {
                result = null;
                return false;
            }

            result = Create(id, parent, initializeParam, onCreateSuccess);
            return result != null;
        }

        //== 풀에서 꺼내거나 새로 만들어 부모와 transform 을 맞추고 활성화까지 마친 인스턴스를 돌려줍니다. 실패하면 null 입니다.
        private T Spawn(string id, Transform parent, string caller)
        {
            EnsureInitialized();

            //== 프리팹은 항목이 함께 들고 있으므로 사전은 한 번만 찾습니다.
            if (!_pool.TryGetValue(id, out PoolEntry entry))
            {
                Log.Error($"[Factory<{typeof(T).Name}>] {caller}: unregistered ID '{id}'", LogColor.Red);
                return null;
            }

            T prefab = entry.Prefab;
            if (ReferenceEquals(prefab, null))
            {
                Log.Error($"[Factory<{typeof(T).Name}>] {caller}: prefab missing for ID '{id}'", LogColor.Red);
                return null;
            }

            //== 풀에서 살아있는 항목 찾기, 없으면 새로 생성
            T fObject = TryAcquireFromPool(entry.Items);
            if (fObject == null)
            {
                //== 처음부터 부모 아래에 만듭니다. 루트에 만든 뒤 옮기면 계층 변경(UI 라면 캔버스 갱신)이 한 번 더 일어납니다.
                fObject = Object.Instantiate(prefab, parent, false);
            }

            //== 공통 초기화
            ActivateAndAttach(fObject, parent, entry);
            return fObject;
        }

        //== 풀에서 살아있는 인스턴스 dequeue. null/destroyed는 폐기.
        private T TryAcquireFromPool(Queue<T> pool)
        {
            while (pool.Count > 0)
            {
                T candidate = pool.Dequeue();

                //== 컴포넌트가 살아 있으면 GameObject 도 살아 있으므로 컴포넌트만 확인합니다.
                if (candidate != null)
                {
                    return candidate;
                }
                //== null이면 외부에서 Destroy된 것 → 폐기하고 다음 항목으로
            }

            return null;
        }

        //== 부모 설정 + transform 초기화 + 인스턴스 활성화.
        //== 비활성 상태에서 자리를 먼저 잡고 켭니다. 켠 뒤에 옮기면 OnEnable 이 이전 부모 아래에서 돌고, 계층 변경 통지도 활성 상태로 한 번 더 나갑니다.
        private static void ActivateAndAttach(T fObject, Transform parent, PoolEntry entry)
        {
            Transform t = fObject.transform;
            if (t.parent != parent)
            {
                //== local 값은 바로 아래에서 덮어쓰므로 world 좌표를 보존하는 계산은 필요 없습니다.
                t.SetParent(parent, false);
            }

            t.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            t.localScale = entry.PrefabLocalScale;

            fObject.gameObject.SetActive(true);
            fObject.OnReturn = entry.ReturnHandler;
            fObject.IsReturned = false;
        }

        //== 인스턴스가 나온 항목으로 반납합니다. 항목이 이미 제거됐으면 풀에 넣지 않고 파괴합니다.
        private void ReturnMethod(PoolEntry entry, FactoryObject data)
        {
            if (data == null)
            {
                return;
            }

            if (data.IsReturned)
            {
                return;
            }

            T typed = data as T;
            if (typed == null)
            {
                Log.Error($"[Factory<{typeof(T).Name}>] ReturnMethod: data is not of type {typeof(T).Name}", LogColor.Red);
                return;
            }

            data.IsReturned = true;
            data.OnReturn = null;

            //== Destroy 는 프레임 끝에 실행되므로 먼저 꺼서 남은 프레임 동안 보이거나 Update 가 돌지 않게 합니다.
            if (entry.IsRemoved)
            {
                data.gameObject.SetActive(false);
                DestroyObject(data.gameObject);
                return;
            }

            //== AutoDestroy 정책 평가
            if (ShouldDestroyOnReturn(entry.Items.Count))
            {
                EnqueueDestroy(data.gameObject);
                return;
            }

            //== 풀에 반납
            data.gameObject.SetActive(false);
            entry.Items.Enqueue(typed);
        }

        //== 자동 파괴 정책: hard 초과면 무조건, soft 초과면 절반 확률.
        private bool ShouldDestroyOnReturn(int currentPoolCount)
        {
            if (!_isAutoDestroy)
            {
                return false;
            }

            if (currentPoolCount >= _hardLimit)
            {
                return true;
            }

            if (currentPoolCount >= _softLimit && Random.value < 0.5f)
            {
                return true;
            }

            return false;
        }

        //== 에디터 모드에서는 Destroy 를 쓸 수 없으므로 DestroyImmediate 로 대신합니다.
        private static void DestroyObject(GameObject target)
        {
            if (target == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(target);
            }
            else
            {
                Object.DestroyImmediate(target);
            }
        }

        #endregion

        #region AutoDestroy

        public void SetAutoDestroy(bool autoDestroy, int softLimit, int hardLimit)
        {
            _isAutoDestroy = autoDestroy;
            _softLimit = Mathf.Max(0, softLimit);
            _hardLimit = Mathf.Max(_softLimit, hardLimit);
            _destroyUnit = Mathf.Max(_softLimit / 5, 5);

            if (_isAutoDestroy && !_destroyRunning && _destroyQueue.Count > 0)
            {
                StartDestroyLoop();
            }
        }

        private void EnqueueDestroy(GameObject fObject)
        {
            if (fObject == null)
            {
                return;
            }

            fObject.SetActive(false);
            _destroyQueue.Enqueue(fObject);

            if (!_destroyRunning)
            {
                StartDestroyLoop();
            }
        }

        private async void StartDestroyLoop()
        {
            if (_destroyRunning)
            {
                return;
            }

            _destroyRunning = true;

            try
            {
                while (_destroyQueue.Count > 0 && Application.isPlaying)
                {
                    int limit = _destroyUnit;
                    while (_destroyQueue.Count > 0 && limit-- > 0)
                    {
                        GameObject fObject = _destroyQueue.Dequeue();
                        if (fObject != null)
                        {
                            Object.Destroy(fObject);
                        }
                    }

                    await Task.Yield();
                }
            }
            finally
            {
                _destroyRunning = false;
            }
        }

        #endregion

        #region Query / Utility

        public virtual bool CanCreate(string id)
        {
            EnsureInitialized();
            return _database.ContainsKey(id);
        }

        public bool IsExist(string id)
        {
            EnsureInitialized();
            return _database.ContainsKey(id);
        }

        public (List<string> ids, System.Action UseEndCallback) GetIDs(System.Type type)
        {
            EnsureInitialized();

            List<string> ids = ListPool<string>.Get();

            for (int i = 0; i < _innerDatas.Count; i++)
            {
                T ui = _innerDatas[i];
                if (ui != null && ui.GetType() == type)
                {
                    ids.Add(ui.ID);
                }
            }

            return (ids, () => ListPool<string>.Release(ids));
        }

        //== 에디터 전용 진단. 호출 자체가 빌드에서 제거됩니다.
        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        public void DuplicateCheck()
        {
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < _innerDatas.Count; i++)
            {
                T data = _innerDatas[i];
                if (data == null)
                {
                    Log.Warning($"[Factory<{typeof(T).Name}>] Index {i}: null data", LogColor.Yellow);
                    continue;
                }

                if (!seen.Add(data.ID))
                {
                    Log.Warning($"[Factory<{typeof(T).Name}>] Duplicate ID '{data.ID}' at index {i}", LogColor.Yellow);
                }
            }
        }

        #endregion
    }
}
