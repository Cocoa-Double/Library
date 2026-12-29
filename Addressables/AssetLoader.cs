using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;

using Cysharp.Threading.Tasks;

using Cocoa.Lib.Util;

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
    public partial class AssetLoader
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

        private const string LogTag = "[AssetLoader]";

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

        #region Private Helpers - Events

        //== 구독자 하나의 예외가 나머지 구독자와 로더 상태 갱신을 막지 않도록 개별로 호출합니다. 구독이 바뀔 때만 배열을 다시 만듭니다.
        private void RaiseLoaded(AssetCacheKey key, object asset)
        {
            SafeEvent.Raise(SafeEvent.GetCachedInvocationList(_assetLoaded, ref _assetLoadedList), key, asset, LogTag, nameof(AssetLoaded));
        }

        private void RaiseReleased(AssetCacheKey key)
        {
            SafeEvent.Raise(SafeEvent.GetCachedInvocationList(_assetReleased, ref _assetReleasedList), key, LogTag, nameof(AssetReleased));
        }

        private void RaiseLoadFailed(AssetCacheKey key, Exception exception)
        {
            SafeEvent.Raise(SafeEvent.GetCachedInvocationList(_assetLoadFailed, ref _assetLoadFailedList), key, exception, LogTag, nameof(AssetLoadFailed));
        }

        #endregion
    }
}
