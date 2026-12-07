using System;
using System.Security.Cryptography;
using System.Text;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// 앱 비밀값과 소유자 ID(계정, Steam ID 등)로 세이브 키를 만듭니다. 같은 비밀값과 소유자면 언제나 같은 키가 나옵니다.
    /// </summary>
    /// <remarks>
    /// 키 = HMAC-SHA256(앱 비밀값, 소유자 ID). 소유자 ID 는 공개된 값이라 그것만으로 키를 만들면 누구나 같은 키를 만들 수 있으므로, 빌드에 넣은 비밀값을 섞습니다.
    /// 소유자를 넘기지 않으면 기기와 계정에 상관없는 하나의 키가 됩니다.
    /// 소유자 ID 는 읽을 때마다 함수로 다시 묻습니다. 계정 SDK 가 늦게 준비되거나 도중에 계정이 바뀌어도 그 시점의 소유자로 키를 만듭니다.
    /// 함수가 null 이나 빈 문자열을 돌려주면 아직 준비되지 않은 것으로 보고 키를 주지 않습니다. 에디터처럼 계정이 없는 환경의 대체값은 함수 안에서 정하세요.
    /// 소유자가 바뀌면 이전 세이브는 새 키로 열리지 않습니다. 계정 연동처럼 소유자가 바뀌는 흐름에서는 이전 소유자의 공급자를 EncryptedSaveStorage 의 fallbackKeyProvider 로 넘기세요.
    /// 메인 스레드에서만 다루세요.
    /// </remarks>
    public sealed class DerivedSaveKeyProvider : ISaveKeyProvider
    {
        #region Fields

        private readonly byte[] _secret;
        private readonly Func<string> _ownerIdProvider;
        private string _cachedOwnerId;
        private byte[] _cachedKey;

        #endregion

        #region Constructors

        /// <param name="appSecret">빌드에 넣는 비밀값. 길고 무작위인 문자열을 쓰세요. 바꾸면 기존 세이브를 열 수 없습니다.</param>
        /// <param name="ownerIdProvider">소유자 ID 를 돌려주는 함수. null 이면 소유자 구분 없이 하나의 키를 씁니다.</param>
        public DerivedSaveKeyProvider(string appSecret, Func<string> ownerIdProvider = null)
        {
            if (string.IsNullOrEmpty(appSecret))
            {
                throw new ArgumentException("앱 비밀값이 비어 있습니다.", nameof(appSecret));
            }

            _secret = Encoding.UTF8.GetBytes(appSecret);
            _ownerIdProvider = ownerIdProvider;
        }

        #endregion

        #region Public API

        public bool TryGetKey(out byte[] key)
        {
            string ownerId = string.Empty;
            if (_ownerIdProvider != null)
            {
                ownerId = _ownerIdProvider();
                if (string.IsNullOrEmpty(ownerId))
                {
                    key = null;
                    return false;
                }
            }

            //== 소유자가 그대로면 같은 배열을 돌려줘 저장소가 다시 만들지 않게 합니다.
            if (_cachedKey == null || !string.Equals(_cachedOwnerId, ownerId, StringComparison.Ordinal))
            {
                using (HMACSHA256 hmac = new HMACSHA256(_secret))
                {
                    _cachedKey = hmac.ComputeHash(Encoding.UTF8.GetBytes("Cocoa.Lib.SaveKey|" + ownerId));
                }

                _cachedOwnerId = ownerId;
            }

            key = _cachedKey;
            return true;
        }

        #endregion
    }
}
