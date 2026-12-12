using System;
using System.Collections.Generic;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 언어 코드마다 어떤 FontGroup(키)을 쓸지 정하는 설정 에셋입니다. LocalizedFonts.Initialize 에 넘깁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 그룹은 직접 참조하지 않고 키(Resources 경로나 Addressables 주소)로만 적습니다. 직접 참조하면 이 설정을 읽는 순간 모든 언어의 폰트가 메모리에 올라오기 때문입니다.
    /// </para>
    /// <para>
    /// 코드는 LanguageMatcher 로 맞춥니다. 정확히 같은 코드 → 같은 언어(지역이 다른 변형, 중국어는 같은 문자 체계까지) → DefaultGroupKey 순서입니다.
    /// 그래서 "es" 하나만 적어도 es-ES, es-419 가 같은 그룹을 쓰고, 라틴 문자 언어는 기본 그룹 하나로 묶을 수 있습니다.
    /// 에디터에서는 같은 언어가 두 번 적혔거나 키가 비어 있으면 경고합니다.
    /// </para>
    /// </remarks>
    [CreateAssetMenu(menuName = "Cocoa/Lib/Localization/Font Settings", fileName = "LocalizedFontSettings")]
    public sealed class LocalizedFontSettings : ScriptableObject
    {
        #region Nested Types

        /// <summary>언어 코드 하나와 그 언어의 FontGroup 키.</summary>
        [Serializable]
        public sealed class Entry
        {
            [Tooltip("언어 코드. 예: ko, ja, zh-Hans, zh-Hant. 지역 없이 적으면 그 언어의 모든 지역에 쓰입니다.")]
            [SerializeField] private string _localeCode;

            [Tooltip("이 언어의 FontGroup 키. Resources 경로(확장자 없음) 또는 Addressables 주소.")]
            [SerializeField] private string _groupKey;

            /// <summary>언어 코드.</summary>
            public string LocaleCode
            {
                get { return _localeCode; }
            }

            /// <summary>FontGroup 키.</summary>
            public string GroupKey
            {
                get { return _groupKey; }
            }
        }

        #endregion

        #region Serialized Fields

        [Tooltip("언어별 폰트 그룹.")]
        [SerializeField] private List<Entry> _entries = new List<Entry>();

        [Tooltip("목록에 맞는 언어가 없을 때 쓸 FontGroup 키. 비우면 그런 언어에서는 폰트를 바꾸지 않습니다.")]
        [SerializeField] private string _defaultGroupKey;

        #endregion

        #region Fields

        //== FindBest 에 넘길 코드 목록과 같은 순서의 키 목록. 처음 쓸 때 만들고, 에디터에서 값을 고치면 다시 만듭니다.
        private List<string> _codes;
        private List<string> _keys;

        //== 코드 → 키 결과 캐시. 같은 코드를 다시 물을 때 FindBest 의 정규화(문자열 할당)를 건너뜁니다. 값이 null(맞는 그룹 없음)인 결과도 기억합니다.
        private Dictionary<string, string> _resolved;

        #endregion

        #region Properties

        /// <summary>언어별 항목.</summary>
        public IReadOnlyList<Entry> Entries
        {
            get { return _entries; }
        }

        /// <summary>맞는 언어가 없을 때 쓸 키. 비어 있으면 null 입니다.</summary>
        public string DefaultGroupKey
        {
            get { return string.IsNullOrEmpty(_defaultGroupKey) ? null : _defaultGroupKey; }
        }

        #endregion

        #region Public API

        /// <summary>
        /// 언어 코드에 맞는 FontGroup 키를 돌려줍니다. 맞는 항목도 기본 키도 없으면 null 입니다.
        /// </summary>
        public string GetGroupKey(string code)
        {
            if (_codes == null)
            {
                BuildLookup();
            }

            string cached;
            if (code != null && _resolved.TryGetValue(code, out cached))
            {
                return cached;
            }

            string key = DefaultGroupKey;
            string matched = LanguageMatcher.FindBest(code, _codes);
            if (matched != null)
            {
                int index = _codes.IndexOf(matched);
                if (index >= 0)
                {
                    key = _keys[index];
                }
            }

            if (code != null)
            {
                _resolved[code] = key;
            }

            return key;
        }

        #endregion

        #region Unity Messages

#if UNITY_EDITOR
        //== 값을 고치면 찾기 표를 버리고, 같은 언어가 두 번 적혔거나 빈 칸이 있으면 알립니다.
        private void OnValidate()
        {
            _codes = null;
            _keys = null;
            _resolved = null;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (entry == null)
                {
                    continue;
                }

                string normalized = LanguageMatcher.Normalize(entry.LocaleCode);
                if (normalized == null || string.IsNullOrEmpty(entry.GroupKey))
                {
                    Log.Warning($"[LocalizedFontSettings] '{name}' 의 {i} 번 항목에 언어 코드나 키가 비어 있습니다.", LogColor.Yellow);
                    continue;
                }

                if (!seen.Add(normalized))
                {
                    Log.Warning($"[LocalizedFontSettings] '{name}' 에 '{normalized}' 가 두 번 있습니다. 먼저 적은 항목을 씁니다.", LogColor.Yellow);
                }
            }
        }
#endif

        #endregion

        #region Private Helpers

        private void BuildLookup()
        {
            List<string> codes = new List<string>(_entries.Count);
            List<string> keys = new List<string>(_entries.Count);
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (entry == null || string.IsNullOrEmpty(entry.LocaleCode) || string.IsNullOrEmpty(entry.GroupKey))
                {
                    continue;
                }

                codes.Add(entry.LocaleCode);
                keys.Add(entry.GroupKey);
            }

            _codes = codes;
            _keys = keys;
            _resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        #endregion
    }
}
