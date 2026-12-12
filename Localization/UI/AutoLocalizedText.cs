using System;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;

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
    /// 같은 오브젝트의 TMP 글자(TextMeshProUGUI, 월드용 TextMeshPro 모두)를 고른 현지화 문자열로 채우고, 언어가 바뀌면 다시 채웁니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 문자열은 Unity 의 LocalizedString 필드로 고릅니다. 인스펙터에서 Unity 가 제공하는 테이블·키 선택기를 그대로 쓰며, 항목은 키 ID 로 저장되므로 테이블에서 키 이름을 바꿔도 연결이 유지됩니다.
    /// LocalizedString.StringChanged 는 구독하지 않습니다. 글자는 항상 Localizer 를 거쳐 가져오므로 미리 캐싱과 필요할 때 조회 두 모드, 그리고 Localizer 의 캐시 규칙이 그대로 적용됩니다.
    /// </para>
    /// <para>
    /// RequireComponent 의 TMP_Text 는 추상 타입이라 Unity 가 대신 붙여 주지 못합니다. TextMeshProUGUI 나 TextMeshPro 를 먼저 붙인 오브젝트에 추가하세요.
    /// </para>
    /// <para>
    /// 적용 시점은 켜질 때(OnEnable)와 언어가 적용될 때(초기화의 첫 적용, 언어 전환)입니다. 매 프레임 Update 는 없습니다.
    /// 언어 알림은 공개 정적 이벤트 대신 Localizer 의 내부 대상 목록으로 받습니다. 컴포넌트마다 += / -= 하면 구독자 수에 비례하는 델리게이트를 매번 새로 만들어,
    /// 목록 칸이 수백 개 켜지고 꺼질 때 O(N²) 비용과 가비지가 생기기 때문입니다. 대상 목록은 등록과 해제가 O(1) 입니다.
    /// 켜질 때는 마지막으로 적용한 언어와 항목이 지금과 같으면 다시 조회하지 않아, 목록 칸을 껐다 켜는 일이 잦아도 비용이 없습니다.
    /// Localizer 가 준비되기 전에는 아무것도 하지 않고, 초기화가 끝나 첫 언어가 적용되면 그때 채웁니다.
    /// </para>
    /// <para>
    /// 참조가 비어 있거나 항목을 찾지 못했거나 조회가 실패하면 글자를 건드리지 않습니다. 디자이너가 넣어 둔 글자가 빈 문자열이나 진단 문자열로 덮이지 않게 하기 위해서입니다.
    /// 미리 캐싱 모드에서는 그 자리에서 동기로 채웁니다. 필요할 때 조회 모드에서는 비동기 조회를 시작하고, 결과가 왔을 때 더 새 요청이 있었거나(항목·인자·언어가 바뀜)
    /// 컴포넌트가 꺼졌거나 파괴됐으면 그 결과를 버립니다. 캐시에 있는 문자열은 같은 프레임에 바로 채워집니다.
    /// </para>
    /// <para>
    /// SetEntry 와 SetArguments 는 각각 바로 다시 적용합니다. 항목과 인자를 함께 바꿀 때는 조회가 두 번 일어나지 않도록 SetEntry(table, entry, args) 하나로 부르세요.
    /// 넘긴 인자 배열은 복사하지 않고 그대로 들고 있습니다. 배열 안의 값을 바꿨다면 Refresh 를 부르세요.
    /// SetArguments(null) 은 인자를 지웁니다. 배열 하나를 인자 하나로 넘기려면 SetArguments(new object[] { array }) 처럼 감싸세요(params 는 배열을 인자 목록 자체로 받습니다).
    /// </para>
    /// <para>
    /// 조회 중 예외가 나도 컴포넌트는 계속 동작하며, 오류는 컴포넌트마다 한 번만 남깁니다.
    /// 에디터의 편집 모드에서는 미리 보기를 하지 않습니다. 글자는 플레이 중 Localizer 가 준비된 뒤에만 채워집니다.
    /// </para>
    /// <code>
    /// // 인스펙터에서 테이블·키를 고르면 끝입니다. 코드로 바꿀 때:
    /// autoText.SetEntry("UI", "stage_title");                 // TableReference, TableEntryReference 는 문자열에서 바로 만들어집니다
    /// autoText.SetEntry("UI", "stage_format", stageNumber);   // 항목과 인자를 한 번에(조회 한 번)
    /// autoText.SetArguments(stageNumber + 1);                 // 인자만 바꾸기
    /// autoText.SetArguments(null);                            // 인자 지우기
    /// </code>
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Text))]
    [AddComponentMenu("Cocoa/Lib/Localization/Auto Localized Text")]
    public sealed class AutoLocalizedText : MonoBehaviour, ILocalizedTarget
    {
        #region Serialized Fields

        [Tooltip("보여 줄 현지화 문자열. 테이블과 키를 고르세요.")]
        [SerializeField] private LocalizedString _text = new LocalizedString();

        #endregion

        #region Constants

        private const string LogTag = "[AutoLocalizedText]";

        #endregion

        #region Fields

        private TMP_Text _label;
        private object[] _arguments;

        //== Localizer 대상 목록 안의 자리. Localizer 만 바꿉니다.
        private int _targetIndex = -1;

        //== 마지막으로 적용한 언어 코드(Localizer.AvailableCodes 의 같은 문자열 인스턴스)와 그 뒤로 항목·인자가 바뀌었는지.
        private string _appliedCode;
        private bool _isDirty = true;

        //== 필요할 때 조회 모드의 늦은 결과를 버리기 위한 요청 번호와, 결과를 기다리는 중인지.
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

            Apply();
        }

        #endregion

        #region Unity Messages

        private void Awake()
        {
            _label = GetComponent<TMP_Text>();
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
        //== 플레이 중 인스펙터에서 항목을 바꾸면 다음 적용 때 반영되게 표시만 합니다.
        private void OnValidate()
        {
            _isDirty = true;
        }
#endif

        #endregion

        #region Public API

        /// <summary>보여 줄 항목을 바꾸고 바로 적용합니다(꺼져 있으면 켜질 때). 인자는 그대로 둡니다.</summary>
        public void SetEntry(TableReference table, TableEntryReference entry)
        {
            SetReference(table, entry);
            MarkDirtyAndApply();
        }

        /// <summary>
        /// 항목과 서식 인자를 함께 바꾸고 한 번만 적용합니다. args 가 비어 있으면 인자를 지웁니다. 배열은 복사하지 않습니다.
        /// </summary>
        /// <remarks>SetEntry 뒤에 SetArguments 를 부르면 조회가 두 번 일어나므로, 둘 다 바꿀 때는 이 오버로드를 쓰세요.</remarks>
        public void SetEntry(TableReference table, TableEntryReference entry, params object[] args)
        {
            SetReference(table, entry);
            _arguments = args != null && args.Length > 0 ? args : null;
            MarkDirtyAndApply();
        }

        /// <summary>
        /// 다른 LocalizedString 이 가리키는 항목으로 바꿉니다. 넘긴 인스턴스를 그대로 들지 않고 참조 값만 복사합니다. null 이면 참조를 비웁니다(글자는 그대로 둡니다).
        /// </summary>
        public void SetEntry(LocalizedString value)
        {
            if (value == null)
            {
                SetEntry(default(TableReference), default(TableEntryReference));
                return;
            }

            SetEntry(value.TableReference, value.TableEntryReference);
        }

        /// <summary>
        /// 서식 인자를 정하고 다시 적용합니다. null 이나 빈 배열이면 인자를 지우고 Get 으로 돌아갑니다. 배열은 복사하지 않습니다.
        /// </summary>
        public void SetArguments(params object[] args)
        {
            _arguments = args != null && args.Length > 0 ? args : null;
            MarkDirtyAndApply();
        }

        /// <summary>지금 언어로 다시 조회해 적용합니다. 인자 배열 안의 값이나 스마트 문자열의 전역 변수가 바뀌었을 때 씁니다.</summary>
        public void Refresh()
        {
            MarkDirtyAndApply();
        }

        #endregion

        #region Private Helpers

        private void SetReference(TableReference table, TableEntryReference entry)
        {
            if (_text == null)
            {
                _text = new LocalizedString();
            }

            _text.SetReference(table, entry);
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
            //== 준비 전에는 아무것도 하지 않습니다. 초기화가 끝나 첫 언어가 적용되면 Localizer 가 다시 부릅니다.
            if (!Localizer.IsReady || _label == null)
            {
                return;
            }

            if (_text == null || _text.IsEmpty)
            {
                //== 빈 참조면 글자를 건드리지 않습니다. 기다리던 이전 결과도 버립니다.
                _requestId++;
                _isPending = false;
                MarkApplied(Localizer.CurrentCode);
                return;
            }

            TableReference table = _text.TableReference;
            TableEntryReference entry = _text.TableEntryReference;

#if COCOALIB_LOCALIZATION_PRELOAD
            try
            {
                string text;
                if (Localizer.TryResolve(table, entry, _arguments, out text))
                {
                    SetLabel(text);
                }
            }
            catch (Exception e)
            {
                LogErrorOnce(e);
            }

            //== 찾지 못해도 적용한 것으로 칩니다. 같은 언어에서 다시 켜질 때마다 같은 누락을 다시 찾지 않기 위해서입니다(Refresh 로 강제할 수 있음).
            MarkApplied(Localizer.CurrentCode);
#else
            int requestId = ++_requestId;
            _isPending = true;
#if COCOALIB_UNITASK
            ApplyAsync(requestId, table, entry, _arguments, Localizer.CurrentCode).Forget();
#else
            ApplyAsync(requestId, table, entry, _arguments, Localizer.CurrentCode);
#endif
#endif
        }

#if !COCOALIB_LOCALIZATION_PRELOAD
        //== 결과가 오기 전에 더 새 요청이 생겼거나 꺼졌거나 파괴됐으면 결과를 버립니다. 결과가 null(없음, 실패)이면 글자를 건드리지 않습니다.
        //== UniTask 가 있으면 UniTaskVoid(Forget), 없으면 async void 입니다. 어느 쪽이든 모든 예외를 안에서 잡으므로 호출부로 새지 않습니다.
#if COCOALIB_UNITASK
        private async Cysharp.Threading.Tasks.UniTaskVoid ApplyAsync(int requestId, TableReference table, TableEntryReference entry, object[] args, string code)
#else
        private async void ApplyAsync(int requestId, TableReference table, TableEntryReference entry, object[] args, string code)
#endif
        {
            string text;
            try
            {
                StringTask task = Localizer.GetOrNullAsync(table, entry, args);
                text = await task;
            }
            catch (Exception e)
            {
                if (this != null && requestId == _requestId)
                {
                    _isPending = false;
                }

                LogErrorOnce(e);
                return;
            }

            if (this == null || requestId != _requestId)
            {
                return;
            }

            _isPending = false;
            SetLabel(text);
            MarkApplied(code);
        }
#endif

        private void MarkApplied(string code)
        {
            _appliedCode = code;
            _isDirty = false;
        }

        //== null(없음)이면 글자를 그대로 두고, 같은 글자면 쓰지 않아 TMP 메시 재생성을 건너뜁니다.
        private void SetLabel(string text)
        {
            if (text == null)
            {
                return;
            }

            if (!string.Equals(_label.text, text, StringComparison.Ordinal))
            {
                _label.text = text;
            }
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
