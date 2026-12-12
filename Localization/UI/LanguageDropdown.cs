using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 같은 오브젝트의 TMP_Dropdown 을 언어 선택 목록으로 만듭니다. 사용 가능한 언어를 그 언어의 이름으로 채우고, 고르면 Localizer.SetLanguageAsync 로 바꿉니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 항목은 Localizer.AvailableCodes 순서이며, 이름은 Display Names 의 지정 → 그 언어 자신의 이름(Locale 의 CultureInfo.NativeName, 예: 한국어, 日本語) → Locale 이름 → 코드 순서로 고릅니다.
    /// NativeName 은 플랫폼의 문화권 데이터에 따라 비어 있거나 영어로 나올 수 있으니, 출시 언어는 Display Names 에 직접 적는 것을 권합니다.
    /// 언어 이름은 언어가 바뀌어도 그대로라 항목은 처음 한 번만 채우고, 이후에는 선택만 지금 언어로 맞춥니다(SetValueWithoutNotify).
    /// </para>
    /// <para>
    /// 고르면 바로 전환을 요청하고, 전환이 끝나기 전에 다시 고르면 무시하고 요청 중인 언어로 되돌립니다. 전환이 실패하면 지금 언어로 되돌립니다.
    /// 선택은 언어가 적용될 때 Localizer 의 내부 대상 목록으로 알림을 받아 맞추므로, 다른 곳에서 언어를 바꿔도 따라갑니다.
    /// </para>
    /// <para>
    /// 모든 언어 이름이 보이려면 모든 문자를 담은 폰트가 필요합니다. Name Font 를 지정하면 켜질 때 캡션 글자와 항목 템플릿의 글자에 그 폰트를 씁니다.
    /// 항목은 목록을 펼칠 때 템플릿에서 복제되므로 템플릿에만 적용하면 되고, TMP_Dropdown 을 상속할 필요가 없습니다.
    /// 이 드롭다운의 글자에는 AutoLocalizedFont 를 붙이지 마세요. 언어 폰트로 바뀌어 다른 문자의 언어 이름이 깨집니다.
    /// 캡션과 템플릿 글자는 켜져 있는 동안 LocalizedFonts 의 정리(이전 그룹의 주 폰트를 쓰던 글자를 새 폰트로 옮기기)에서 빠집니다.
    /// 목록을 펼칠 때 복제되는 항목 글자는 제외 목록에 넣지 않으므로, Name Font 는 반드시 어떤 언어 그룹의 주 폰트와도 다른 폰트여야 합니다.
    /// 그러면 정리가 옮기는 대상(이전 그룹의 주 폰트)에 걸리지 않습니다. Name Font 가 현재 그룹의 폰트와 같으면 에디터·개발 빌드에서 경고합니다.
    /// </para>
    /// <para>
    /// 값을 항목 번호로 다루므로 TMP_Dropdown 의 MultiSelect 는 끕니다(켜져 있으면 경고하고 끔). 다른 곳에서 언어가 바뀔 때 목록이 펼쳐져 있으면 닫습니다.
    /// </para>
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Dropdown))]
    [AddComponentMenu("Cocoa/Lib/Localization/Language Dropdown")]
    public sealed class LanguageDropdown : MonoBehaviour, ILocalizedTarget
    {
        #region Nested Types

        /// <summary>언어 코드 하나의 표시 이름 지정.</summary>
        [Serializable]
        public sealed class DisplayName
        {
            [Tooltip("언어 코드. 예: ko, en, zh-Hans")]
            [SerializeField] private string _code;

            [Tooltip("목록에 보일 이름. 예: 한국어, English, 简体中文")]
            [SerializeField] private string _name;

            /// <summary>언어 코드.</summary>
            public string Code
            {
                get { return _code; }
            }

            /// <summary>표시 이름.</summary>
            public string Name
            {
                get { return _name; }
            }
        }

        #endregion

        #region Serialized Fields

        [Tooltip("언어별 표시 이름. 적지 않은 언어는 그 언어 자신의 이름(NativeName)을 씁니다.")]
        [SerializeField] private List<DisplayName> _displayNames = new List<DisplayName>();

        [Tooltip("모든 언어 이름을 보여 줄 폰트(모든 문자를 담은 폰트). 비우면 드롭다운의 폰트를 그대로 씁니다.")]
        [SerializeField] private TMP_FontAsset _nameFont;

        [Tooltip("Name Font 에 쓸 머티리얼. 비우면 그 폰트의 기본 머티리얼입니다.")]
        [SerializeField] private Material _nameMaterial;

        #endregion

        #region Constants

        private const string LogTag = "[LanguageDropdown]";

        #endregion

        #region Fields

        private TMP_Dropdown _dropdown;
        private UnityAction<int> _valueChangedHandler;

        //== 항목 순서와 같은 언어 코드. 처음 채울 때 한 번 만듭니다.
        private readonly List<string> _codes = new List<string>();
        private bool _isFilled;

        //== Localizer 대상 목록 안의 자리. Localizer 만 바꿉니다.
        private int _targetIndex = -1;

        //== 코드에서 선택을 맞추는 중인지(onValueChanged 를 무시), 요청 중인 언어 코드.
        private bool _isUpdating;
        private string _requestedCode;

        #endregion

        #region ILocalizedTarget

        int ILocalizedTarget.TargetIndex
        {
            get { return _targetIndex; }
            set { _targetIndex = value; }
        }

        void ILocalizedTarget.OnLanguageApplied(bool initialized)
        {
            if (_targetIndex < 0)
            {
                return;
            }

            //== 펼쳐진 목록은 그 순간의 선택으로 만든 복사본이라 맞춰지지 않으므로 닫습니다.
            if (_dropdown.IsExpanded)
            {
                _dropdown.Hide();
            }

            EnsureFilled();
            if (_requestedCode == null)
            {
                SelectCode(Localizer.CurrentCode);
            }
        }

        #endregion

        #region Unity Messages

        //== 리스너는 한 번만 답니다. 켜고 끌 때마다 붙였다 떼면 UnityEvent 의 호출 목록을 매번 다시 만듭니다. 꺼져 있을 때의 호출은 처리기에서 무시합니다.
        private void Awake()
        {
            _dropdown = GetComponent<TMP_Dropdown>();
            if (_dropdown.MultiSelect)
            {
                Log.Warning($"{LogTag} '{name}' 의 MultiSelect 를 끕니다. 언어 선택은 한 번에 하나입니다.", LogColor.Yellow);
                _dropdown.MultiSelect = false;
            }

            _valueChangedHandler = OnValueChanged;
            _dropdown.onValueChanged.AddListener(_valueChangedHandler);
        }

        private void OnEnable()
        {
            Localizer.RegisterTarget(this);
            ApplyNameFont();
            SetNameTextsExcluded(true);

            if (Localizer.IsReady)
            {
                EnsureFilled();
                SelectCode(_requestedCode ?? Localizer.CurrentCode);
            }
        }

        private void OnDisable()
        {
            Localizer.UnregisterTarget(this);
            SetNameTextsExcluded(false);
        }

        private void OnDestroy()
        {
            if (_dropdown != null)
            {
                _dropdown.onValueChanged.RemoveListener(_valueChangedHandler);
            }
        }

        #endregion

        #region Private Helpers

        private void OnValueChanged(int index)
        {
            if (!isActiveAndEnabled || _isUpdating || index < 0 || index >= _codes.Count)
            {
                return;
            }

            //== 전환을 요청해 둔 동안에는 새로 고른 것을 무시하고 요청 중인 언어로 되돌립니다.
            if (_requestedCode != null)
            {
                SelectCode(_requestedCode);
                return;
            }

            string code = _codes[index];
            if (string.Equals(code, Localizer.CurrentCode, StringComparison.Ordinal))
            {
                return;
            }

            _requestedCode = code;
#if COCOALIB_UNITASK
            RequestAsync(code).Forget();
#else
            RequestAsync(code);
#endif
        }

        //== 전환을 기다린 뒤, 실패했으면 지금 언어로 되돌립니다. 성공이면 언어 알림에서 이미 맞춰져 있습니다.
#if COCOALIB_UNITASK
        private async Cysharp.Threading.Tasks.UniTaskVoid RequestAsync(string code)
#else
        private async void RequestAsync(string code)
#endif
        {
            bool changed = false;
            try
            {
                changed = await Localizer.SetLanguageAsync(code);
            }
            catch (Exception e)
            {
                Log.Error($"{LogTag} 언어 전환 요청 중 예외 발생({code}): {e}", LogColor.Red);
            }

            if (this == null)
            {
                return;
            }

            _requestedCode = null;
            if (!changed || isActiveAndEnabled)
            {
                SelectCode(Localizer.CurrentCode);
            }
        }

        //== 항목을 한 번만 채웁니다. 개수가 같으면 기존 OptionData 의 글자만 바꿉니다.
        private void EnsureFilled()
        {
            if (_isFilled)
            {
                return;
            }

            IReadOnlyList<string> codes = Localizer.AvailableCodes;
            if (codes.Count == 0)
            {
                return;
            }

            _codes.Clear();
            List<TMP_Dropdown.OptionData> options = _dropdown.options;
            for (int i = 0; i < codes.Count; i++)
            {
                string code = codes[i];
                string text = GetDisplayName(code);
                _codes.Add(code);
                if (i < options.Count && options[i] != null)
                {
                    options[i].text = text;
                }
                else if (i < options.Count)
                {
                    options[i] = new TMP_Dropdown.OptionData(text);
                }
                else
                {
                    options.Add(new TMP_Dropdown.OptionData(text));
                }
            }

            if (options.Count > codes.Count)
            {
                options.RemoveRange(codes.Count, options.Count - codes.Count);
            }

            _isFilled = true;
        }

        private void SelectCode(string code)
        {
            int index = code != null ? _codes.IndexOf(code) : -1;
            if (index < 0)
            {
                return;
            }

            _isUpdating = true;
            try
            {
                _dropdown.SetValueWithoutNotify(index);
                _dropdown.RefreshShownValue();
            }
            finally
            {
                _isUpdating = false;
            }
        }

        //== 지정 이름 → 그 언어 자신의 이름(NativeName) → Locale 이름 → 코드.
        private string GetDisplayName(string code)
        {
            for (int i = 0; i < _displayNames.Count; i++)
            {
                DisplayName entry = _displayNames[i];
                if (entry != null && !string.IsNullOrEmpty(entry.Name) && string.Equals(LanguageMatcher.Normalize(entry.Code), LanguageMatcher.Normalize(code), StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Name;
                }
            }

            try
            {
                ILocalesProvider provider = LocalizationSettings.AvailableLocales;
                Locale locale = provider != null ? provider.GetLocale(code) : null;
                if (locale != null)
                {
                    CultureInfo culture = locale.Identifier.CultureInfo;
                    if (culture != null && !string.IsNullOrEmpty(culture.NativeName))
                    {
                        return culture.NativeName;
                    }

                    if (!string.IsNullOrEmpty(locale.LocaleName))
                    {
                        return locale.LocaleName;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning($"{LogTag} '{code}' 의 이름을 찾지 못해 코드를 씁니다: {e.Message}", LogColor.Yellow);
            }

            return code;
        }

        //== 캡션과 템플릿 글자를 LocalizedFonts 의 정리(새 폰트로 옮기기)에서 빼거나 다시 넣습니다. Name Font 를 쓰지 않으면 빼지 않습니다.
        private void SetNameTextsExcluded(bool excluded)
        {
            if (_nameFont == null)
            {
                return;
            }

            TMP_Text caption = _dropdown.captionText;
            TMP_Text item = _dropdown.itemText;
            if (excluded)
            {
                LocalizedFonts.ExcludeText(caption);
                LocalizedFonts.ExcludeText(item);
            }
            else
            {
                LocalizedFonts.IncludeText(caption);
                LocalizedFonts.IncludeText(item);
            }
        }

        //== 캡션 글자와 항목 템플릿 글자에 언어 이름 폰트를 씁니다. 항목은 펼칠 때 템플릿에서 복제되므로 템플릿에만 적용하면 됩니다.
        private void ApplyNameFont()
        {
            if (_nameFont == null)
            {
                return;
            }

            ApplyNameFont(_dropdown.captionText);
            ApplyNameFont(_dropdown.itemText);
        }

        private void ApplyNameFont(TMP_Text label)
        {
            if (label == null)
            {
                return;
            }

            if (label.font != _nameFont)
            {
                label.font = _nameFont;
            }

            Material material = _nameMaterial != null ? _nameMaterial : _nameFont.material;
            if (material != null && label.fontSharedMaterial != material)
            {
                label.fontSharedMaterial = material;
            }
        }

        #endregion
    }
}
