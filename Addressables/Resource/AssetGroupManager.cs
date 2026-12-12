using System;
using System.Collections.Generic;
using UnityEngine;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

using Object = UnityEngine.Object;

namespace Cocoa.Lib.Assets
{
    /// <summary>
    /// 로드한 에셋을 그룹 단위로 묶어 관리하는 콜백 기반 리소스 매니저입니다.
    /// 씬이나 컨텐츠 단위로 그룹을 나눠 두면 떠날 때 <see cref="ReleaseGroup"/> 한 번으로 정리할 수 있습니다.
    /// </summary>
    /// <remarks>
    /// 로더는 <see cref="ResourceHandler.Loader"/> 를 쓰며 참조 카운트 규칙은 AssetLoader 와 같습니다.
    /// 같은 키를 두 그룹에 로드하면 참조가 2 가 되고, 두 그룹을 모두 해제해야 실제로 언로드됩니다.
    /// <para>
    /// 그룹은 참조마다 (로더, 캐시 키, 로더 세대) 를 기억하고 해제할 때 세대를 함께 넘깁니다.
    /// 그 사이 로더의 ReleaseAll 이 불렸다면 그 참조는 이미 정리된 것이므로, 같은 키로 새로 로드된 항목의 참조를 줄이지 않습니다.
    /// </para>
    /// <para>
    /// 그룹을 해제한 뒤에 끝난 로드는 그 그룹에 들어가지 않습니다. 콜백을 부르지 않고 바로 해제합니다.
    /// 참조도 진행 중인 로드도 없는 그룹은 목록에서 지웁니다.
    /// </para>
    /// <para>
    /// 다른 어셈블리(예: Spine 통합)는 partial 로 이 클래스를 확장할 수 없습니다. 대신 <see cref="Load{T}"/> 에 해당 타입을 넘기거나,
    /// 직접 로드한 참조를 <see cref="Track{T}"/>, <see cref="TrackLabel{T}"/> 로 그룹에 넘기면 됩니다.
    /// </para>
    /// <para>
    /// 로드 실패는 AssetLoader 가 에러 로그로 남기므로 이 클래스는 같은 실패를 다시 기록하지 않습니다. 모든 메서드는 메인 스레드에서 호출해야 합니다.
    /// </para>
    /// </remarks>
    public static partial class AssetGroupManager
    {
        #region Nested Types

        //== 그룹에 들어간 참조 하나. 해제할 때 타입별 델리게이트 없이 캐시 키로 바로 해제합니다.
        //== 로더와 그 로더의 세대를 함께 기억해, ResourceHandler.Loader 가 바뀌었거나 로더가 ReleaseAll 된 뒤에도 정확히 해제합니다.
        private readonly struct TrackedAsset
        {
            public readonly AssetLoader Loader;
            public readonly AssetCacheKey Key;
            public readonly int Generation;

            public TrackedAsset(AssetLoader loader, AssetCacheKey key, int generation)
            {
                Loader = loader;
                Key = key;
                Generation = generation;
            }
        }

        private sealed class GroupState
        {
            //== ReleaseGroup 이 목록을 통째로 바꿔 끼우므로 readonly 가 아닙니다. 목록은 풀에서 빌려 씁니다.
            public List<TrackedAsset> Assets = RentTrackedList();

            //== ReleaseGroup 때마다 1 증가합니다. 로드 시작 때의 값과 다르면 그 사이에 그룹이 해제된 것입니다.
            public int Generation;

            //== 이 그룹으로 진행 중인 로드 수. 0 이 아니면 그룹을 지우지 않아 진행 중인 로드가 세대를 비교할 대상이 남습니다.
            public int PendingCount;
        }

        #endregion

        #region Constants

        /// <summary>그룹을 지정하지 않았을 때 쓰는 기본 그룹.</summary>
        public const string DefaultGroup = "default";

        //== 풀에 남겨 둘 목록 수의 상한. 넘치는 것은 버려 GC 에 맡깁니다.
        private const int MaxPooledListCount = 8;

        #endregion

        #region Static

        private static readonly Dictionary<string, GroupState> _groupByName = new Dictionary<string, GroupState>(StringComparer.Ordinal);

        //== 그룹 목록 풀. 그룹을 해제하고 다시 만들 때마다 목록을 새로 할당하지 않게 합니다. 메인 스레드에서만 씁니다.
        private static readonly Stack<List<TrackedAsset>> _trackedListPool = new Stack<List<TrackedAsset>>();

        #endregion

        #region Initialization

        //== 도메인 리로드를 끈 상태로 플레이를 다시 시작하면 이전 실행의 그룹이 남습니다.
        //== 그 참조는 이전 실행의 로더 것이라 해제하지 않고 버립니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _groupByName.Clear();
            _trackedListPool.Clear();
        }

        #endregion

        #region Public API - Load

        /// <summary>
        /// 임의 타입 에셋을 로드해 그룹에 등록합니다. 성공하면 onLoaded 를 부르며, 해제는 그룹 해제가 맡습니다.
        /// </summary>
        /// <param name="key">Addressables 키.</param>
        /// <param name="onLoaded">성공 시 호출됩니다.</param>
        /// <param name="group">등록할 그룹. 비어 있으면 DefaultGroup 입니다.</param>
        /// <param name="onFailed">실패 시 호출됩니다. 생략할 수 있습니다.</param>
        public static void Load<T>(string key, Action<T> onLoaded, string group = DefaultGroup, Action<Exception> onFailed = null)
            where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                HandleError(key, new ArgumentException("키가 비어 있습니다.", nameof(key)), onFailed);
                return;
            }

            LoadAndTrackAsync(ResourceHandler.Loader, key, ResolveGroup(group), onLoaded, onFailed).Forget();
        }

        #endregion

        #region Public API - Group

        /// <summary>
        /// 이미 로드해 참조를 가진 단일 에셋의 해제 책임을 그룹에 넘깁니다. 넘긴 뒤에는 직접 Release 하면 안 됩니다.
        /// </summary>
        /// <param name="key">로드할 때 쓴 Addressables 키.</param>
        /// <param name="group">넘겨받을 그룹. 비어 있으면 DefaultGroup 입니다.</param>
        /// <param name="loader">참조를 준 로더. null 이면 ResourceHandler.Loader 입니다.</param>
        /// <remarks>로더의 현재 세대를 함께 기록하므로, 참조를 받은 직후(로더의 ReleaseAll 전)에 호출해야 합니다.</remarks>
        public static void Track<T>(string key, string group = DefaultGroup, AssetLoader loader = null) where T : Object
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("키가 비어 있습니다.", nameof(key));
            }

            AddTracked(ResolveGroup(group), loader ?? ResourceHandler.Loader, AssetCacheKey.ForAsset<T>(key));
        }

        /// <summary>
        /// 이미 라벨로 로드해 참조를 가진 에셋 묶음의 해제 책임을 그룹에 넘깁니다. 넘긴 뒤에는 직접 ReleaseByLabel 하면 안 됩니다.
        /// </summary>
        /// <param name="label">로드할 때 쓴 Addressables 라벨.</param>
        /// <param name="group">넘겨받을 그룹. 비어 있으면 DefaultGroup 입니다.</param>
        /// <param name="loader">참조를 준 로더. null 이면 ResourceHandler.Loader 입니다.</param>
        public static void TrackLabel<T>(string label, string group = DefaultGroup, AssetLoader loader = null) where T : Object
        {
            if (string.IsNullOrEmpty(label))
            {
                throw new ArgumentException("라벨이 비어 있습니다.", nameof(label));
            }

            AddTracked(ResolveGroup(group), loader ?? ResourceHandler.Loader, AssetCacheKey.ForLabel<T>(label));
        }

        /// <summary>그룹의 모든 참조를 해제합니다. 없는 그룹이면 아무것도 하지 않습니다.</summary>
        /// <remarks>이 그룹으로 진행 중이던 로드는 끝나는 즉시 해제되며 콜백을 부르지 않습니다.</remarks>
        public static void ReleaseGroup(string group)
        {
            if (string.IsNullOrEmpty(group) || !_groupByName.TryGetValue(group, out GroupState state))
            {
                return;
            }

            state.Generation++;

            //== 목록을 새것으로 바꿔 끼운 뒤 옛 목록으로 해제합니다. 해제 중 구독자가 같은 그룹에 다시 로드하거나
            //== 다른 그룹을 해제해도(재진입) 순회 중인 목록이 바뀌지 않습니다.
            List<TrackedAsset> released = state.Assets;
            state.Assets = RentTrackedList();
            RemoveGroupIfIdle(group, state);

            for (int i = 0; i < released.Count; i++)
            {
                TrackedAsset tracked = released[i];
                try
                {
                    tracked.Loader.Release(tracked.Key, tracked.Generation);
                }
                catch (Exception e)
                {
                    Log.Error($"[AssetGroupManager] '{group}' 그룹의 '{tracked.Key}' 해제 실패: {e}", LogColor.Red);
                }
            }

            ReturnTrackedList(released);
        }

        /// <summary>모든 그룹을 해제합니다.</summary>
        public static void ReleaseAllGroups()
        {
            List<string> names = new List<string>(_groupByName.Keys);
            for (int i = 0; i < names.Count; i++)
            {
                ReleaseGroup(names[i]);
            }
        }

        /// <summary>그룹에 등록된 참조 수.</summary>
        public static int GetGroupCount(string group)
        {
            if (string.IsNullOrEmpty(group))
            {
                return 0;
            }

            return _groupByName.TryGetValue(group, out GroupState state) ? state.Assets.Count : 0;
        }

        /// <summary>참조가 하나 이상 있는 그룹 이름을 result 에 채웁니다.</summary>
        /// <param name="result">결과를 받을 목록. 기존 내용은 지웁니다.</param>
        /// <returns>채운 그룹 수.</returns>
        public static int GetGroupNames(List<string> result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            result.Clear();
            foreach (KeyValuePair<string, GroupState> pair in _groupByName)
            {
                if (pair.Value.Assets.Count > 0)
                {
                    result.Add(pair.Key);
                }
            }

            return result.Count;
        }

        #endregion

        #region Private Helpers - Group

        private static string ResolveGroup(string group)
        {
            return string.IsNullOrEmpty(group) ? DefaultGroup : group;
        }

        private static GroupState GetOrCreateGroup(string group)
        {
            if (!_groupByName.TryGetValue(group, out GroupState state))
            {
                state = new GroupState();
                _groupByName.Add(group, state);
            }

            return state;
        }

        private static void AddTracked(string group, AssetLoader loader, AssetCacheKey key)
        {
            GetOrCreateGroup(group).Assets.Add(new TrackedAsset(loader, key, loader.Generation));
        }

        //== 진행 중인 로드를 하나 등록하고 그 그룹과 시작 시점의 세대를 돌려줍니다. 끝나면 반드시 EndPending 을 불러야 합니다.
        private static GroupState BeginPending(string group, out int generation)
        {
            GroupState state = GetOrCreateGroup(group);
            state.PendingCount++;
            generation = state.Generation;
            return state;
        }

        private static void EndPending(string group, GroupState state)
        {
            state.PendingCount--;
            RemoveGroupIfIdle(group, state);
        }

        //== 참조도 진행 중인 로드도 없으면 지웁니다. 진행 중인 로드가 있으면 그 로드가 세대를 비교해야 하므로 남깁니다.
        //== 지운 뒤 같은 이름으로 새로 만들어지면 세대가 0 부터 다시 시작하지만, 그 시점에 옛 세대를 들고 있는 로드는 없습니다.
        private static void RemoveGroupIfIdle(string group, GroupState state)
        {
            if (state.Assets.Count > 0 || state.PendingCount > 0)
            {
                return;
            }

            if (_groupByName.TryGetValue(group, out GroupState current) && current == state)
            {
                _groupByName.Remove(group);

                //== 지운 그룹은 더 이상 쓰이지 않으므로(진행 중인 로드가 없을 때만 지웁니다) 빈 목록을 풀에 돌려줍니다.
                ReturnTrackedList(state.Assets);
                state.Assets = null;
            }
        }

        private static List<TrackedAsset> RentTrackedList()
        {
            return _trackedListPool.Count > 0 ? _trackedListPool.Pop() : new List<TrackedAsset>();
        }

        private static void ReturnTrackedList(List<TrackedAsset> list)
        {
            list.Clear();
            if (_trackedListPool.Count < MaxPooledListCount)
            {
                _trackedListPool.Push(list);
            }
        }

        //== 로드 시작 때의 그룹 세대와 같을 때만 등록합니다. 다르면 그 사이 그룹이 해제된 것입니다.
        //== 로더 세대는 결과를 받은 지금 읽습니다. 성공 결과를 받은 시점의 로더 세대가 그 참조의 세대입니다.
        private static bool TryTrack(GroupState state, int generation, AssetLoader loader, AssetCacheKey key)
        {
            if (state.Generation != generation)
            {
                return false;
            }

            state.Assets.Add(new TrackedAsset(loader, key, loader.Generation));
            return true;
        }

        #endregion

        #region Private Helpers - Load

        private static async UniTaskVoid LoadAndTrackAsync<T>(
            AssetLoader loader,
            string key,
            string group,
            Action<T> onLoaded,
            Action<Exception> onFailed)
            where T : Object
        {
            GroupState state = BeginPending(group, out int generation);
            T asset;

            try
            {
                try
                {
                    asset = await loader.LoadAsync<T>(key);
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

                if (!TryTrack(state, generation, loader, AssetCacheKey.ForAsset<T>(key)))
                {
                    loader.Release<T>(key);
                    Log.Info($"[AssetGroupManager] '{group}' 그룹이 로드 도중 해제되어 '{key}' 를 바로 해제합니다.");
                    return;
                }
            }
            finally
            {
                EndPending(group, state);
            }

            InvokeSafe(onLoaded, asset, key);
        }

        private static void InvokeSafe<T>(Action<T> callback, T value, string key)
        {
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(value);
            }
            catch (Exception e)
            {
                Log.Error($"[AssetGroupManager] '{key}' 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        //== logWhenUnhandled 가 false 면 AssetLoader 가 이미 원인을 기록한 실패라 onFailed 가 없어도 다시 기록하지 않습니다.
        private static void HandleError(string key, Exception exception, Action<Exception> onFailed, bool logWhenUnhandled = true)
        {
            if (onFailed == null)
            {
                if (logWhenUnhandled)
                {
                    Log.Error($"[AssetGroupManager] '{key}' 요청 실패: {exception.Message}", LogColor.Red);
                }

                return;
            }

            try
            {
                onFailed(exception);
            }
            catch (Exception e)
            {
                Log.Error($"[AssetGroupManager] '{key}' 의 onFailed 콜백에서 예외 발생: {e}", LogColor.Red);
            }
        }

        #endregion
    }
}
