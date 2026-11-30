using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Assets
{
    /// <summary>
    /// AssetLoader 캐시에서 에셋 하나를 식별하는 키입니다. 주소와 요청 타입의 조합입니다.
    /// </summary>
    /// <remarks>
    /// 같은 주소라도 Sprite 와 Texture2D 처럼 다른 타입으로 요청하면 Addressables 핸들이 따로 생기므로 타입까지 키에 넣습니다.
    /// 라벨 로드는 요청 타입이 IList{T} 라서 같은 문자열의 단일 에셋 키와 겹치지 않습니다.
    /// 키를 직접 만들 때는 <see cref="ForAsset{T}"/> 와 <see cref="ForLabel{T}"/> 를 쓰면 로더와 같은 규칙으로 만들어집니다.
    /// </remarks>
    public readonly struct AssetCacheKey : IEquatable<AssetCacheKey>
    {
        #region Fields

        private readonly string _address;
        private readonly Type _assetType;

        #endregion

        #region Properties

        /// <summary>Addressables 주소 또는 라벨.</summary>
        public string Address
        {
            get { return _address; }
        }

        /// <summary>요청한 에셋 타입. 라벨 로드는 IList{T} 입니다.</summary>
        public Type AssetType
        {
            get { return _assetType; }
        }

        /// <summary>default 로 만든 빈 키인지 여부.</summary>
        public bool IsEmpty
        {
            get { return _address == null; }
        }

        #endregion

        #region Initialization

        /// <param name="address">Addressables 주소 또는 라벨.</param>
        /// <param name="assetType">요청 타입.</param>
        public AssetCacheKey(string address, Type assetType)
        {
            _address = address ?? throw new ArgumentNullException(nameof(address));
            _assetType = assetType ?? throw new ArgumentNullException(nameof(assetType));
        }

        /// <summary>단일 에셋 로드(LoadAsync{T})의 캐시 키를 만듭니다.</summary>
        public static AssetCacheKey ForAsset<T>(string address)
        {
            return new AssetCacheKey(address, typeof(T));
        }

        /// <summary>라벨 로드(LoadByLabelAsync{T})의 캐시 키를 만듭니다.</summary>
        public static AssetCacheKey ForLabel<T>(string label)
        {
            return new AssetCacheKey(label, typeof(IList<T>));
        }

        #endregion

        #region Public API - Equality

        public bool Equals(AssetCacheKey other)
        {
            //== Type 은 런타임 타입마다 인스턴스가 하나뿐이라 참조 비교로 충분합니다. string.Equals 는 서수 비교입니다.
            return ReferenceEquals(_assetType, other._assetType) && string.Equals(_address, other._address);
        }

        public override bool Equals(object obj)
        {
            return obj is AssetCacheKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int addressHash = _address != null ? _address.GetHashCode() : 0;
                int typeHash = _assetType != null ? _assetType.GetHashCode() : 0;
                return (addressHash * 397) ^ typeHash;
            }
        }

        public override string ToString()
        {
            return $"{(_assetType != null ? _assetType.Name : "null")}@{_address}";
        }

        public static bool operator ==(AssetCacheKey left, AssetCacheKey right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(AssetCacheKey left, AssetCacheKey right)
        {
            return !left.Equals(right);
        }

        #endregion
    }
}
