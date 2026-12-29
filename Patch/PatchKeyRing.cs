using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// keyId → 서명 확인기 목록입니다. <see cref="Default"/> 는 처음 쓰일 때 Resources/CocoaPatchTrustStore 를 읽습니다.
    /// </summary>
    /// <remarks>
    /// 등록은 키를 더하기만 합니다. 같은 keyId 를 다시 등록하면 앞의 것을 바꿉니다. 등록과 조회는 잠금으로 보호돼 여러 스레드에서 불러도 됩니다.
    /// </remarks>
    public sealed class PatchKeyRing : IPatchKeyResolver
    {
        #region Constants

        /// <summary>Default 가 자동으로 읽는 Resources 경로.</summary>
        public const string DefaultResourceName = "CocoaPatchTrustStore";

        /// <summary>개발용 키 접두사. 릴리스 빌드(에디터도 개발 빌드도 아닌 빌드)는 이 접두사의 키로 서명된 매니페스트를 거부합니다.</summary>
        public const string DevKeyPrefix = "dev-";

        /// <summary>RSA 공개 지수 기본값(65537, Base64).</summary>
        public const string DefaultExponent = "AQAB";

        #endregion

        #region Static Fields

        private static readonly object DefaultGate = new object();
        private static PatchKeyRing _default;
        private static bool _defaultStoreLoaded;

        #endregion

        #region Fields

        private readonly object _gate = new object();
        private readonly Dictionary<string, ISignatureVerifier> _verifiers = new Dictionary<string, ISignatureVerifier>(StringComparer.Ordinal);

        #endregion

        #region Properties

        /// <summary>
        /// 앱 전역 키 목록. 처음 쓰일 때 Resources/CocoaPatchTrustStore 가 있으면 그 키를 담습니다.
        /// Resources 를 읽지 못하면(메인 스레드가 아닌 곳에서 처음 쓰임 등) 실패를 저장하지 않고 다음에 쓰일 때 다시 읽습니다. 코드로 등록한 키는 그대로 남습니다.
        /// </summary>
        public static PatchKeyRing Default
        {
            get
            {
                lock (DefaultGate)
                {
                    if (_default == null)
                    {
                        _default = new PatchKeyRing();
                    }

                    if (!_defaultStoreLoaded)
                    {
                        _defaultStoreLoaded = LoadDefaultStore(_default);
                    }

                    return _default;
                }
            }
        }

        /// <summary>Default 가 Resources 의 Trust Store 를 읽었는지(에셋이 없어도 읽기를 마쳤으면 true). 예외로 못 읽었으면 false 이고 다음에 다시 읽습니다.</summary>
        internal static bool IsDefaultStoreLoaded
        {
            get
            {
                lock (DefaultGate)
                {
                    return _defaultStoreLoaded;
                }
            }
        }

        /// <summary>등록된 키 수.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _verifiers.Count;
                }
            }
        }

        /// <summary>이 빌드가 dev- 키를 거부하는지. 에디터와 Development Build 가 아니면 true 입니다.</summary>
        public static bool RejectsDevKeys
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return false;
#else
                return true;
#endif
            }
        }

        #endregion

        #region Public API

        /// <summary>확인기를 직접 등록합니다.</summary>
        public void Register(string keyId, ISignatureVerifier verifier)
        {
            if (string.IsNullOrEmpty(keyId))
            {
                throw new ArgumentException("keyId 가 비었습니다.", nameof(keyId));
            }

            if (verifier == null)
            {
                throw new ArgumentNullException(nameof(verifier));
            }

            lock (_gate)
            {
                _verifiers[keyId] = verifier;
            }
        }

        /// <summary>Base64 모듈러스와 지수로 RSA 공개키를 등록합니다. 3072 비트 미만이면 예외를 던집니다.</summary>
        public void RegisterRsa(string keyId, string modulusBase64, string exponentBase64 = DefaultExponent)
        {
            Register(keyId, RsaSignatureVerifier.FromBase64(modulusBase64, exponentBase64));
        }

        /// <summary>공개키 항목을 등록합니다. 형식이 틀리면 경고만 남기고 false.</summary>
        public bool TryRegister(PatchPublicKey key)
        {
            if (key == null || string.IsNullOrEmpty(key.keyId))
            {
                return false;
            }

            try
            {
                RegisterRsa(key.keyId, key.modulus, string.IsNullOrEmpty(key.exponent) ? DefaultExponent : key.exponent);
                return true;
            }
            catch (Exception e)
            {
                Log.Warning($"[Patch] 공개키 '{key.keyId}' 를 등록하지 못했습니다: {e.Message}");
                return false;
            }
        }

        /// <summary>keyId 를 뺍니다.</summary>
        public bool Unregister(string keyId)
        {
            lock (_gate)
            {
                return keyId != null && _verifiers.Remove(keyId);
            }
        }

        public bool TryGetVerifier(string keyId, out ISignatureVerifier verifier)
        {
            lock (_gate)
            {
                if (keyId == null)
                {
                    verifier = null;
                    return false;
                }

                return _verifiers.TryGetValue(keyId, out verifier);
            }
        }

        /// <summary>keyId 가 개발용 키 이름인지.</summary>
        public static bool IsDevKey(string keyId)
        {
            return keyId != null && keyId.StartsWith(DevKeyPrefix, StringComparison.Ordinal);
        }

        #endregion

        #region Private Helpers

        //== Resources 를 읽었으면(에셋이 없어도) true. 예외로 읽지 못했으면 false 라 다음에 다시 읽습니다.
        private static bool LoadDefaultStore(PatchKeyRing ring)
        {
            try
            {
                PatchTrustStore store = Resources.Load<PatchTrustStore>(DefaultResourceName);
                if (store != null)
                {
                    store.RegisterTo(ring);
                }

                return true;
            }
            catch (Exception e)
            {
                //== 메인 스레드가 아닌 곳에서 처음 불리면 Resources.Load 가 실패합니다. 코드 등록만으로도 쓸 수 있게 경고만 남기고, 다음에 쓰일 때 다시 읽습니다.
                Log.Warning($"[Patch] Resources/{DefaultResourceName} 를 읽지 못했습니다(다음에 다시 시도): {e.Message}");
                return false;
            }
        }

        #endregion
    }
}
