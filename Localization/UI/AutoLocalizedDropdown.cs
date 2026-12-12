using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;

using Cocoa.Lib.Util;

#if !COCOALIB_LOCALIZATION_PRELOAD
#if COCOALIB_UNITASK
using StringTask = Cysharp.Threading.Tasks.UniTask<string>;
#else
using StringTask = System.Threading.Tasks.Task<string>;
#endif
#endif

namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 같은 오브젝트의 TMP_Dropdown 항목 글자를 고른 현지화 문자열 목록으로 채우고, 언어가 바뀌면 다시 채웁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 정해진 선택지(그래픽 품질, 언어 이름, 난이도처럼 개수와 순서가 고정된 목록)를 위한 컴포넌트입니다.
    /// 인벤토리나 서버에서 받은 목록처럼 내용이 바뀌는 드롭다운은 코드에서 Localizer 로 직접 채우세요.
    /// </para>
    /// <para>
    /// 항목은 목록 순서대로 채웁니다. 개수가 같으면 기존 OptionData 의 글자만 바꾸므로(이미지 유지), 언어를 바꿀 때마다 ClearOptions/AddOptions 로 항목을 새로 만들지 않습니다.
    /// 비어 있는 참조, 찾지 못한 항목, 실패한 조회의 칸은 이미 있던 글자를 그대로 둡니다. 목록이 비어 있으면(지정하지 않았거나 SetOptions(null)) 드롭다운의 기존 항목을 지우지 않습니다.
    /// </para>
    /// <para>
    /// 지금 선택된 번호는 새 개수 안으로 맞춘 뒤 SetValueWithoutNotify 로 되돌리므로 onValueChanged 는 불리지 않습니다. 번호가 바뀌었는지 알아야 하면 value 를 직접 확인하세요.
    /// MultiSelect 가 켜진 드롭다운은 value 가 선택 비트 마스크라, 새 개수를 넘는 항목의 비트만 지웁니다(-1 인 "모두 선택"과 31 개 이상은 그대로 둠).
    /// MultiSelect 속성은 uGUI 2.0(Unity 6 에 통합된 TextMeshPro, 별도 패키지로는 TMP 3.2 이상)에 있으며, 이 어셈블리는 uGUI 2.0 이상에서만 컴파일됩니다.
    /// 언어가 바뀔 때 목록이 펼쳐져 있으면 이전 언어 글자가 남은 목록을 닫습니다(Hide).
    /// </para>
    /// <para>
    /// 미리 캐싱 모드에서는 동기로 한 번에 채웁니다. 필요할 때 조회 모드에서는 모든 항목의 조회를 먼저 시작한 뒤 차례로 기다리므로 조회가 병렬로 진행되고,
    /// 모두 끝나면 한 번에 적용합니다. 결과가 오기 전에 더 새 요청이 생겼거나 꺼졌거나 파괴됐으면 결과를 버립니다.
    /// 적용 시점, 준비 전 동작, 언어 알림 방식(Localizer 내부 대상 목록), 예외 처리(컴포넌트마다 한 번 기록)는 AutoLocalizedText 와 같습니다. 매 프레임 Update 는 없습니다.
    /// </para>
    /// <code>
    /// // 인스펙터의 Options 목록에 항목을 순서대로 넣으면 끝입니다. 코드로 바꿀 때:
    /// List&lt;LocalizedString&gt; qualities = new List&lt;LocalizedString&gt;
    /// {
    ///     new LocalizedString("Settings", "quality_low"),
    ///     new LocalizedString("Settings", "quality_high"),
    /// };
    /// autoDropdown.SetOptions(qualities);
    /// </code>
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Dropdown))]
    [AddComponentMenu("Cocoa/Lib/Localization/Auto Localized Dropdown")]
    public sealed class AutoLocalizedDropdown : MonoBehaviour, ILocalizedTarget
    {
        #region Serialized Fields

        [Tooltip("드롭다운 항목에 보여 줄 현지화 문자열. 순서대로 항목이 됩니다.")]
        [SerializeField] private List<LocalizedString> _options = new List<LocalizedString>();

        #endregion

        #region Constants

        private const string LogTag = "[AutoLocalizedDropdown]";

        #endregion

        #region Fields

        private TMP_Dropdown _dropdown;

        //== Localizer 대상 목록 안의 자리. Localizer 만 바꿉니다.
        private int _targetIndex = -1;

#if COCOALIB_LOCALIZATION_PRELOAD
        //== 항목 글자를 모으는 버퍼. 개수가 늘 때만 다시 만듭니다. null 칸은 "기존 글자 유지" 입니다.
        private string[] _texts = Array.Empty<string>();
#endif

        private string _appliedCode;
        private bool _isDirty = true;
        private int _requestId;
        private bool _isPending;
        private bool _hasLoggedError;

        #endregion

        #region ILocalizedTarget

        int ILocalizedTarget.TargetIndex
        {
            get { return _targetIndex; }
            set { _targetIndex = value; }
        }

        void ILocalizedTarget.OnLanguageApplied(bool initialized)
        {
            _isDirty = true;

            //== 알림을 도는 사이 꺼져 목록에서 빠졌으면 조회하지 않고, 다시 켜질 때 적용합니다.
            if (_targetIndex < 0)
            {
                return;
            }

            HideIfExpanded();
            Apply();
        }

        #endregion

        #region Unity Messages

        private void Awake()
        {
            _dropdown = GetComponent<TMP_Dropdown>();
        }

        private void OnEnable()
        {
            Localizer.RegisterTarget(this);
            if (_isDirty || !ReferenceEquals(_appliedCode, Localizer.CurrentCode))
            {
                Apply();
            }
        }

        private void OnDisable()
        {
            Localizer.UnregisterTarget(this);

            //== 기다리던 결과는 버리고, 다시 켜질 때 새로 조회하게 합니다.
            _requestId++;
            if (_isPending)
            {
                _isPending = false;
                _isDirty = true;
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            _isDirty = true;
        }
#endif

        #endregion

        #region Public API

        /// <summary>
        /// 항목 목록을 바꾸고 바로 적용합니다(꺼져 있으면 켜질 때). 넘긴 LocalizedString 인스턴스를 그대로 들지 않고 참조 값만 복사합니다. null 항목은 빈 참조가 됩니다.
        /// </summary>
        /// <remarks>null 이나 빈 목록이면 드롭다운의 기존 항목은 그대로 둡니다. 목록이 펼쳐져 있으면 닫습니다.</remarks>
        public void SetOptions(IReadOnlyList<LocalizedString> options)
        {
            _options.Clear();
            if (options != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    LocalizedString source = options[i];
                    _options.Add(source != null ? new LocalizedString(source.TableReference, source.TableEntryReference) : new LocalizedString());
                }
            }

            HideIfExpanded();
            MarkDirtyAndApply();
        }

        /// <summary>지금 언어로 모든 항목을 다시 조회해 적용합니다. 목록이 펼쳐져 있으면 닫습니다.</summary>
        public void Refresh()
        {
            HideIfExpanded();
            MarkDirtyAndApply();
        }

        #endregion

        #region Private Helpers

        //== 펼쳐진 목록은 그 순간의 항목으로 만든 복사본이라 글자를 바꿔도 갱신되지 않으므로 닫습니다.
        private void HideIfExpanded()
        {
            if (_dropdown != null && _dropdown.IsExpanded)
            {
                _dropdown.Hide();
            }
        }

        private void MarkDirtyAndApply()
        {
            _isDirty = true;
            if (isActiveAndEnabled)
            {
                Apply();
            }
        }

        private void Apply()
        {
            if (!Localizer.IsReady || _dropdown == null)
            {
                return;
            }

            int count = _options.Count;
            if (count == 0)
            {
                //== 지정한 항목이 없으면 디자이너가 넣어 둔 항목을 지우지 않습니다.
                _requestId++;
                _isPending = false;
                MarkApplied(Localizer.CurrentCode);
                return;
            }

#if COCOALIB_LOCALIZATION_PRELOAD
            if (_texts.Length < count)
            {
                _texts = new string[count];
            }

            for (int i = 0; i < count; i++)
            {
                LocalizedString option = _options[i];
                _texts[i] = null;
                if (option == null || option.IsEmpty)
                {
                    continue;
                }

                try
                {
                    string text;
                    if (Localizer.TryResolve(option.TableReference, option.TableEntryReference, null, out text))
                    {
                        _texts[i] = text;
                    }
                }
                catch (Exception e)
                {
                    LogErrorOnce(e);
                }
            }

            try
            {
                ApplyTexts(_texts, count);
            }
            catch (Exception e)
            {
                LogErrorOnce(e);
            }

            MarkApplied(Localizer.CurrentCode);
#else
            int requestId = ++_requestId;
            _isPending = true;
#if COCOALIB_UNITASK
            ApplyAsync(requestId, count, Localizer.CurrentCode).Forget();
#else
            ApplyAsync(requestId, count, Localizer.CurrentCode);
#endif
#endif
        }

#if !COCOALIB_LOCALIZATION_PRELOAD
        //== 모든 항목의 조회를 먼저 시작한 뒤 차례로 기다립니다. 첫 항목을 기다리는 동안 나머지도 진행되므로 전체 시간은 가장 느린 항목 하나에 가깝습니다.
        //== 배열은 적용할 때마다 만들지만 언어 알림 때만 불리므로 문제되지 않습니다.
        //== UniTask 가 있으면 UniTaskVoid(Forget), 없으면 async void 입니다. 모든 예외를 안에서 잡습니다.
#if COCOALIB_UNITASK
        private async Cysharp.Threading.Tasks.UniTaskVoid ApplyAsync(int requestId, int count, string code)
#else
        private async void ApplyAsync(int requestId, int count, string code)
#endif
        {
            StringTask[] tasks = new StringTask[count];
            bool[] requested = new bool[count];
            string[] texts = new string[count];

            for (int i = 0; i < count; i++)
            {
                LocalizedString option = _options[i];
                if (option == null || option.IsEmpty)
                {
                    continue;
                }

                try
                {
                    tasks[i] = Localizer.GetOrNullAsync(option.TableReference, option.TableEntryReference, null);
                    requested[i] = true;
                }
                catch (Exception e)
                {
                    LogErrorOnce(e);
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (!requested[i])
                {
                    continue;
                }

                //== 항목 하나의 실패가 나머지를 막지 않게 따로 잡습니다. 실패한 칸(null)은 기존 글자를 유지합니다.
                try
                {
                    texts[i] = await tasks[i];
                }
                catch (Exception e)
                {
                    LogErrorOnce(e);
                }
            }

            if (this == null || requestId != _requestId)
            {
                return;
            }

            _isPending = false;
            try
            {
                ApplyTexts(texts, count);
            }
            catch (Exception e)
            {
                LogErrorOnce(e);
            }

            MarkApplied(code);
        }
#endif

        //== 개수가 같으면 기존 OptionData 의 글자만 바꾸고, 다르면 모자란 만큼 더하고 남는 만큼 뺍니다. null 글자는 기존 글자를 유지합니다.
        private void ApplyTexts(string[] texts, int count)
        {
            List<TMP_Dropdown.OptionData> options = _dropdown.options;
            for (int i = 0; i < count; i++)
            {
                string text = texts[i];
                if (i < options.Count)
                {
                    TMP_Dropdown.OptionData option = options[i];
                    if (option == null)
                    {
                        options[i] = new TMP_Dropdown.OptionData(text ?? string.Empty);
                    }
                    else if (text != null && !string.Equals(option.text, text, StringComparison.Ordinal))
                    {
                        option.text = text;
                    }
                }
                else
                {
                    options.Add(new TMP_Dropdown.OptionData(text ?? string.Empty));
                }
            }

            if (options.Count > count)
            {
                options.RemoveRange(count, options.Count - count);
            }

            //== 단일 선택이면 번호를 새 개수 안으로 맞추고, 다중 선택이면 비트 마스크에서 없어진 항목의 비트를 지웁니다. 어느 쪽이든 onValueChanged 없이 되돌립니다.
            int value = _dropdown.value;
            if (!_dropdown.MultiSelect)
            {
                value = Mathf.Clamp(value, 0, count - 1);
            }
            else if (value != -1 && count < 31)
            {
                //== -1(모두 선택)과 31 개 이상은 int 비트 마스크로 줄일 수 없으므로 그대로 둡니다.
                value &= (1 << count) - 1;
            }

            if (value != _dropdown.value)
            {
                _dropdown.SetValueWithoutNotify(value);
            }

            _dropdown.RefreshShownValue();
        }

        private void MarkApplied(string code)
        {
            _appliedCode = code;
            _isDirty = false;
        }

        private void LogErrorOnce(Exception e)
        {
            if (_hasLoggedError)
            {
                return;
            }

            _hasLoggedError = true;

            //== 파괴된 뒤에 도착한 예외일 수 있어 name 을 바로 읽지 않습니다(파괴된 오브젝트의 name 은 예외를 던집니다).
            string objectName = this != null ? name : "(destroyed)";
            Log.Error($"{LogTag} '{objectName}' 문자열 조회 중 예외 발생: {e}", LogColor.Red);
        }

        #endregion
    }
}
