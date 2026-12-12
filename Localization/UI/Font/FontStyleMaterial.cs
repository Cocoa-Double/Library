using System;
using UnityEngine;

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// FontGroup 안의 이름 붙은 스타일 하나입니다. 같은 폰트에 외곽선, 그림자처럼 다른 머티리얼을 쓰는 글자를 이름으로 고릅니다.
    /// </summary>
    /// <remarks>
    /// 게임마다 다른 스타일 열거형 대신 문자열 이름을 씁니다. 라이브러리가 게임의 스타일 목록을 알 필요가 없고, 언어마다 같은 이름으로 서로 다른 머티리얼을 둘 수 있습니다.
    /// 머티리얼은 그 그룹의 폰트 아틀라스로 만든 것이어야 합니다. 다른 폰트의 머티리얼을 넣으면 글자가 깨져 보입니다.
    /// </remarks>
    [Serializable]
    public sealed class FontStyleMaterial
    {
        #region Serialized Fields

        [Tooltip("스타일 이름. AutoLocalizedFont 의 Style 과 맞춥니다. 예: Outline, Shadow")]
        [SerializeField] private string _name;

        [Tooltip("이 스타일에 쓸 머티리얼. 그룹 폰트의 아틀라스로 만든 머티리얼이어야 합니다.")]
        [SerializeField] private Material _material;

        #endregion

        #region Properties

        /// <summary>스타일 이름.</summary>
        public string Name
        {
            get { return _name; }
        }

        /// <summary>이 스타일의 머티리얼.</summary>
        public Material Material
        {
            get { return _material; }
        }

        #endregion
    }
}
