using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

using Cocoa.Lib.Util;

using Conditional = System.Diagnostics.ConditionalAttribute;

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 한 언어(또는 같은 글자를 쓰는 언어 묶음)가 쓰는 TMP 폰트와 스타일별 머티리얼을 묶은 에셋입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 한중일 폰트처럼 큰 폰트는 언어마다 하나씩만 메모리에 있어야 합니다. 그래서 씬이나 프리팹은 이 에셋을 직접 참조하지 않고,
    /// LocalizedFontSettings 의 키(Resources 경로나 Addressables 주소)로만 가리킵니다. 직접 참조하면 씬을 열 때 모든 언어의 폰트가 함께 올라옵니다.
    /// </para>
    /// <para>
    /// GetMaterial 은 스타일 이름으로 머티리얼을 찾습니다. 이름이 비어 있으면 폰트의 기본 머티리얼, 없는 이름이면 에디터·개발 빌드에서 한 번 경고하고 기본 머티리얼을 돌려줍니다.
    /// 찾기 표는 처음 쓸 때 한 번 만들고, 에디터에서 값을 고치면(OnValidate) 다시 만듭니다.
    /// </para>
    /// </remarks>
    [CreateAssetMenu(menuName = "Cocoa/Lib/Localization/Font Group", fileName = "FontGroup")]
    public sealed class FontGroup : ScriptableObject
    {
        #region Serialized Fields

        [Tooltip("이 언어에 쓸 TMP 폰트.")]
        [SerializeField] private TMP_FontAsset _font;

        [Tooltip("이름 붙은 스타일 머티리얼. 비어 있는 스타일 이름은 폰트의 기본 머티리얼을 씁니다.")]
        [SerializeField] private List<FontStyleMaterial> _styles = new List<FontStyleMaterial>();

        #endregion

        #region Fields

        private Dictionary<string, Material> _lookup;
        private HashSet<string> _warnedStyles;

        #endregion

        #region Properties

        /// <summary>이 그룹의 TMP 폰트.</summary>
        public TMP_FontAsset Font
        {
            get { return _font; }
        }

        /// <summary>폰트의 기본 머티리얼. 폰트가 없으면 null 입니다.</summary>
        public Material DefaultMaterial
        {
            get { return _font != null ? _font.material : null; }
        }

        /// <summary>등록된 스타일 목록.</summary>
        public IReadOnlyList<FontStyleMaterial> Styles
        {
            get { return _styles; }
        }

        #endregion

        #region Public API

        /// <summary>
        /// 스타일 이름의 머티리얼을 돌려줍니다. 비어 있거나 없는 이름이면 폰트의 기본 머티리얼입니다.
        /// </summary>
        public Material GetMaterial(string style)
        {
            if (string.IsNullOrEmpty(style))
            {
                return DefaultMaterial;
            }

            if (_lookup == null)
            {
                BuildLookup();
            }

            Material material;
            if (_lookup.TryGetValue(style, out material) && material != null)
            {
                return material;
            }

            WarnMissingStyle(style);
            return DefaultMaterial;
        }

        #endregion

        #region Internal API

        //== 이 그룹이 쓰는 머티리얼(기본 + 스타일)을 모읍니다. 언어를 바꾼 뒤 꺼진 TMP 글자에 남은 이전 머티리얼 참조를 찾는 데 씁니다.
        internal void CollectMaterials(HashSet<Material> into)
        {
            Material defaultMaterial = DefaultMaterial;
            if (defaultMaterial != null)
            {
                into.Add(defaultMaterial);
            }

            for (int i = 0; i < _styles.Count; i++)
            {
                FontStyleMaterial style = _styles[i];
                if (style != null && style.Material != null)
                {
                    into.Add(style.Material);
                }
            }
        }

        #endregion

        #region Unity Messages

#if UNITY_EDITOR
        private void OnValidate()
        {
            _lookup = null;
            _warnedStyles = null;
        }
#endif

        #endregion

        #region Private Helpers

        private void BuildLookup()
        {
            _lookup = new Dictionary<string, Material>(_styles.Count, StringComparer.Ordinal);
            for (int i = 0; i < _styles.Count; i++)
            {
                FontStyleMaterial style = _styles[i];
                if (style == null || string.IsNullOrEmpty(style.Name))
                {
                    continue;
                }

                //== 같은 이름이 두 번 있으면 먼저 적은 것을 씁니다.
                if (!_lookup.ContainsKey(style.Name))
                {
                    _lookup.Add(style.Name, style.Material);
                }
            }
        }

        [Conditional("UNITY_EDITOR")]
        [Conditional("DEVELOPMENT_BUILD")]
        private void WarnMissingStyle(string style)
        {
            if (_warnedStyles == null)
            {
                _warnedStyles = new HashSet<string>(StringComparer.Ordinal);
            }

            if (_warnedStyles.Add(style))
            {
                Log.Warning($"[FontGroup] '{name}' 에 '{style}' 스타일이 없어 기본 머티리얼을 씁니다.", LogColor.Yellow);
            }
        }

        #endregion
    }
}
