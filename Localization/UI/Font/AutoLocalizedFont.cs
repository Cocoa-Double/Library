using TMPro;
using UnityEngine;

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 같은 오브젝트의 TMP 글자(TextMeshProUGUI, 월드용 TextMeshPro 모두)에 지금 언어의 폰트(LocalizedFonts.Current)와 스타일 머티리얼을 적용합니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// RequireComponent 의 TMP_Text 는 추상 타입이라 Unity 가 대신 붙여 주지 못합니다. TextMeshProUGUI 나 TextMeshPro 를 먼저 붙인 오브젝트에 추가하세요.
    /// </para>
    /// <para>
    /// 폰트를 먼저 바꾸고(같으면 건너뜀) 그다음 Style 이름의 머티리얼을 씁니다. TMP 는 폰트를 바꾸면 머티리얼을 그 폰트의 기본값으로 되돌리기 때문입니다.
    /// 그룹이 없으면(LocalizedFonts 를 쓰지 않거나 이 언어에 지정된 그룹이 없음) 아무것도 하지 않아 디자이너가 넣은 폰트가 그대로 남습니다.
    /// </para>
    /// <para>
    /// LocalizedFonts 가 현재 그룹을 바꿀 때 직접 알립니다. 언어 전환에서는 글자(AutoLocalizedText)보다 먼저, 같은 프레임에 바뀝니다.
    /// 언어가 달라도 그룹이 같으면 아무 일도 하지 않습니다. 꺼져 있던 동안 그룹이 바뀌었으면 켜질 때 한 번 적용합니다. 매 프레임 Update 는 없습니다.
    /// 언어 선택 드롭다운(LanguageDropdown)의 글자처럼 모든 언어 이름을 한 폰트로 보여야 하는 곳에는 붙이지 마세요.
    /// </para>
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Text))]
    [AddComponentMenu("Cocoa/Lib/Localization/Auto Localized Font")]
    public sealed class AutoLocalizedFont : MonoBehaviour
    {
        #region Serialized Fields

        [Tooltip("FontGroup 의 스타일 이름. 비우면 폰트의 기본 머티리얼을 씁니다. 예: Outline, Shadow")]
        [SerializeField] private string _style;

        #endregion

        #region Fields

        private TMP_Text _label;

        //== 마지막으로 적용한 LocalizedFonts 버전. 켜질 때 같으면 다시 적용하지 않습니다.
        private int _appliedVersion = -1;

        #endregion

        #region Properties

        /// <summary>FontGroup 의 스타일 이름. 바꾸면 바로 다시 적용합니다(꺼져 있으면 켜질 때).</summary>
        public string Style
        {
            get { return _style; }
            set
            {
                if (string.Equals(_style, value, System.StringComparison.Ordinal))
                {
                    return;
                }

                _style = value;
                Refresh();
            }
        }

        //== LocalizedFonts 대상 목록 안의 자리. LocalizedFonts 만 바꿉니다.
        internal int FontTargetIndex { get; set; } = -1;

        #endregion

        #region Unity Messages

        private void Awake()
        {
            _label = GetComponent<TMP_Text>();
        }

        private void OnEnable()
        {
            LocalizedFonts.RegisterTarget(this);
            if (_appliedVersion != LocalizedFonts.Version)
            {
                Apply();
            }
        }

        private void OnDisable()
        {
            LocalizedFonts.UnregisterTarget(this);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            _appliedVersion = -1;
        }
#endif

        #endregion

        #region Public API

        /// <summary>지금 그룹으로 다시 적용합니다.</summary>
        public void Refresh()
        {
            _appliedVersion = -1;
            if (isActiveAndEnabled)
            {
                Apply();
            }
        }

        #endregion

        #region Internal API

        //== LocalizedFonts 가 현재 그룹을 바꿨을 때 부릅니다. 알림을 도는 사이 꺼져 목록에서 빠졌으면 켜질 때 적용합니다.
        internal void OnFontGroupChanged()
        {
            if (FontTargetIndex < 0)
            {
                return;
            }

            Apply();
        }

        #endregion

        #region Private Helpers

        private void Apply()
        {
            if (_label == null)
            {
                return;
            }

            _appliedVersion = LocalizedFonts.Version;
            FontGroup group = LocalizedFonts.Current;
            if (group == null || group.Font == null)
            {
                return;
            }

            //== 폰트를 먼저 바꿉니다. TMP 는 폰트를 바꾸면 머티리얼을 그 폰트의 기본값으로 되돌립니다.
            if (_label.font != group.Font)
            {
                _label.font = group.Font;
            }

            Material material = group.GetMaterial(_style);
            if (material != null && _label.fontSharedMaterial != material)
            {
                _label.fontSharedMaterial = material;
            }
        }

        #endregion
    }
}
