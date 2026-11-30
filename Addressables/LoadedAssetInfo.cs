using System;

namespace Cocoa.Lib.Assets
{
    /// <summary>
    /// AssetLoader 캐시에 있는 항목 하나의 상태 스냅샷입니다. 디버깅과 모니터링 용도입니다.
    /// </summary>
    /// <remarks>
    /// AssetLoader.GetLoadedAssetsInfo 로 조회합니다. 조회 시점의 값을 복사한 것이라 이후 변화는 반영되지 않습니다.
    /// </remarks>
    public readonly struct LoadedAssetInfo
    {
        #region Fields

        private readonly AssetCacheKey _key;
        private readonly int _refCount;
        private readonly bool _isLoaded;
        private readonly DateTime _loadedAt;

        #endregion

        #region Properties

        /// <summary>캐시 키 (주소 + 타입).</summary>
        public AssetCacheKey Key
        {
            get { return _key; }
        }

        /// <summary>현재 참조 카운트.</summary>
        public int RefCount
        {
            get { return _refCount; }
        }

        /// <summary>로드가 끝나 사용할 수 있는 상태인지 여부. false 면 아직 로드 중입니다.</summary>
        public bool IsLoaded
        {
            get { return _isLoaded; }
        }

        /// <summary>로드가 끝난 시각(UTC). 로드 중이면 default 입니다.</summary>
        public DateTime LoadedAt
        {
            get { return _loadedAt; }
        }

        #endregion

        #region Initialization

        internal LoadedAssetInfo(AssetCacheKey key, int refCount, bool isLoaded, DateTime loadedAt)
        {
            _key = key;
            _refCount = refCount;
            _isLoaded = isLoaded;
            _loadedAt = loadedAt;
        }

        #endregion

        #region Public API - Formatting

        public override string ToString()
        {
            string status = _isLoaded ? "loaded" : "loading";
            //== 저장은 UTC 로 하고, 사람이 읽는 문자열에서만 로컬 시각으로 바꿉니다.
            string time = _isLoaded ? _loadedAt.ToLocalTime().ToString("HH:mm:ss") : "-";
            return $"{_key} (refs: {_refCount}, status: {status}, at: {time})";
        }

        #endregion
    }
}
