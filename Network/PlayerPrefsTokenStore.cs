using System;
using UnityEngine;

namespace Cocoa.Lib.Network
{
    /// <summary>
    /// PlayerPrefs 에 리프레시 토큰을 저장하는 기본 구현입니다.
    /// </summary>
    /// <remarks>
    /// PlayerPrefs 는 암호화되지 않습니다. 키 이름을 알아보기 어렵게 정하고, 보안이 중요하면 플랫폼 보안 저장소를 쓰는 구현으로 바꾸세요.
    /// </remarks>
    public sealed class PlayerPrefsTokenStore : ITokenStore
    {
        #region Fields

        private readonly string _key;

        #endregion

        #region Constructors

        /// <param name="key">PlayerPrefs 키.</param>
        public PlayerPrefsTokenStore(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("키가 비어 있습니다.", nameof(key));
            }

            _key = key;
        }

        #endregion

        #region Public API

        public string GetRefreshToken()
        {
            return PlayerPrefs.GetString(_key, string.Empty);
        }

        public void SetRefreshToken(string refreshToken)
        {
            PlayerPrefs.SetString(_key, refreshToken ?? string.Empty);
            PlayerPrefs.Save();
        }

        public void Clear()
        {
            PlayerPrefs.DeleteKey(_key);
            PlayerPrefs.Save();
        }

        #endregion
    }
}
