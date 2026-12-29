using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Patch
{
    /// <summary>신뢰하는 공개키 하나입니다. 서명 도구(Cocoa/Lib/Hotfix/서명 키)가 만드는 공개키 JSON 과 같은 모양입니다.</summary>
    [Serializable]
    public sealed class PatchPublicKey
    {
        [Tooltip("매니페스트의 keyId 와 같은 값. 개발용 키는 dev- 로 시작하며 릴리스 빌드에서 거부됩니다")]
        public string keyId;

        [Tooltip("RSA 모듈러스 n (Base64)")]
        [TextArea(2, 6)]
        public string modulus;

        [Tooltip("RSA 공개 지수 e (Base64, 보통 AQAB)")]
        public string exponent = PatchKeyRing.DefaultExponent;
    }

    /// <summary>
    /// 신뢰하는 공개키 목록 에셋입니다. Resources 폴더에 "CocoaPatchTrustStore" 이름으로 두면 <see cref="PatchKeyRing.Default"/> 가 처음 쓰일 때 자동으로 읽습니다.
    /// </summary>
    /// <remarks>
    /// 키 교체: 새 키를 이 목록에 더해 앱을 업데이트한 뒤, 새 키로 서명을 시작하고, 옛 버전 사용자가 충분히 줄면 옛 키를 뺍니다.
    /// 원격으로 키를 바꾸는 기능은 일부러 없습니다. 키 목록을 원격으로 바꿀 수 있으면 유출된 키 하나로 신뢰 목록 자체를 바꿀 수 있기 때문입니다.
    /// 코드 핫픽스는 씬을 읽기 전에 적용되므로(BeforeSceneLoad), 핫픽스를 쓰면 이 에셋을 Resources 에 두거나 AfterAssembliesLoaded 시점에 코드로 등록해야 합니다.
    /// </remarks>
    [CreateAssetMenu(fileName = PatchKeyRing.DefaultResourceName, menuName = "Cocoa/Lib/Patch Trust Store")]
    public sealed class PatchTrustStore : ScriptableObject
    {
        #region Fields

        [SerializeField] private List<PatchPublicKey> _keys = new List<PatchPublicKey>();

        #endregion

        #region Properties

        /// <summary>등록된 공개키.</summary>
        public IReadOnlyList<PatchPublicKey> Keys
        {
            get { return _keys; }
        }

        #endregion

        #region Public API

        /// <summary>모든 키를 keyRing 에 등록합니다. 형식이 틀린 키는 건너뛰고 경고합니다.</summary>
        public int RegisterTo(PatchKeyRing keyRing)
        {
            if (keyRing == null)
            {
                throw new ArgumentNullException(nameof(keyRing));
            }

            int count = 0;
            for (int i = 0; i < _keys.Count; i++)
            {
                //== 릴리스 빌드는 dev- 키 서명을 어차피 거부하지만, 신뢰 목록에서도 빼 둡니다(실수로 거부 규칙이 바뀌어도 개발용 키가 출시 빌드에서 믿어지지 않게).
                if (PatchKeyRing.RejectsDevKeys && _keys[i] != null && PatchKeyRing.IsDevKey(_keys[i].keyId))
                {
                    continue;
                }

                if (keyRing.TryRegister(_keys[i]))
                {
                    count++;
                }
            }

            return count;
        }

        #endregion
    }
}
