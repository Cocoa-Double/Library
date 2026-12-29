using UnityEngine;
using UnityEngine.UI;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Reddot
{
    /// <summary>
    /// 버튼 클릭이나 창이 열리고 닫힐 때 레드닷 개수를 바꾸는 컴포넌트입니다. 코드 없이 인스펙터에서 연결합니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// 우편 메뉴 버튼 : Key=Mail,      When=클릭,   Do=개수 빼기       → 누를 때마다 Mail 1 감소, Hamburger 도 1 감소
    /// 인벤토리 창    : Key=Inventory, When=꺼질 때, Do=아래까지 모두 끄기 → 창을 닫으면 인벤토리 아래 레드닷이 모두 꺼짐
    /// 아이템 칸 버튼 : Key=NewItem,   Use Id,     When=클릭, Do=끄기   → 칸을 채울 때 SetId(itemId), 누르면 그 아이템만 꺼짐
    /// </code>
    /// <para>
    /// 개수 빼기/끄기는 자기 개수만 바꿉니다. Mail 을 SetCount·Add 로 셀 때는 맞지만, Inventory 처럼 아래 레드닷 때문에 켜진 부모에는 아무 효과가 없으니
    /// 그럴 때는 '아래까지 모두 끄기'를 쓰세요.
    /// </para>
    /// <para>
    /// '꺼질 때'는 기본으로 이 오브젝트 자신이 꺼질 때만 실행합니다(Only When Self Disabled). 씬 전환, 앱 종료, 파괴, 부모가 꺼지는 경우에는 실행하지 않아
    /// 사용자가 보지도 않은 레드닷이 지워지지 않습니다. 창을 부모째로 끄는 구조라면 이 옵션을 끄세요.
    /// </para>
    /// <para>
    /// Use Id 와 '켜질 때'를 함께 쓰면 SetId 로 ID 가 바뀌는 순간에도 실행합니다. 재사용 칸은 보통 먼저 켜고 나중에 ID 를 채우기 때문입니다.
    /// </para>
    /// </remarks>
    [AddComponentMenu("Cocoa/Lib/Reddot Action")]
    public sealed class ReddotAction : MonoBehaviour
    {
        #region Nested Types

        /// <summary>언제 실행할지.</summary>
        public enum Trigger
        {
            /// <summary>Run 을 직접 부를 때만.</summary>
            [InspectorName("직접 호출 (Run)")]
            Manual,

            /// <summary>버튼을 누를 때.</summary>
            [InspectorName("클릭")]
            Click,

            /// <summary>오브젝트가 켜질 때(창을 열 때).</summary>
            [InspectorName("켜질 때 (창 열기)")]
            Enable,

            /// <summary>오브젝트가 꺼질 때(창을 닫을 때).</summary>
            [InspectorName("꺼질 때 (창 닫기)")]
            Disable
        }

        /// <summary>무엇을 할지.</summary>
        public enum Operation
        {
            /// <summary>꺼져 있으면 자기 개수를 1 로. 이미 켜져 있으면 그대로.</summary>
            [InspectorName("켜기")]
            On,

            /// <summary>자기 개수를 0 으로. 아래 레드닷은 그대로.</summary>
            [InspectorName("끄기")]
            Off,

            /// <summary>자기 개수에 Amount 를 더함.</summary>
            [InspectorName("개수 더하기")]
            Add,

            /// <summary>자기 개수에서 Amount 를 뺌.</summary>
            [InspectorName("개수 빼기")]
            Subtract,

            /// <summary>자기와 아래 모든 레드닷을 0 으로.</summary>
            [InspectorName("아래까지 모두 끄기")]
            Clear
        }

        #endregion

        #region Serialized Fields

        [Tooltip("바꿀 레드닷 키. 목록에서 고르세요.")]
        [ReddotKey]
        [SerializeField] private string _key;

        [Tooltip("아이템 칸처럼 칸마다 다른 레드닷일 때만 켜세요. 켜면 코드에서 SetId(아이템ID) 를 불러야 동작합니다.")]
        [SerializeField] private bool _useId;

        [Tooltip("언제 실행할지.")]
        [SerializeField] private Trigger _when = Trigger.Click;

        [Tooltip("무엇을 할지. 아래 레드닷 때문에 켜진 부모를 끄려면 '아래까지 모두 끄기'를 고르세요.")]
        [SerializeField] private Operation _do = Operation.Subtract;

        [Tooltip("더하거나 뺄 개수. 1 이상.")]
        [ShowIf(nameof(_do), Operation.Add, Operation.Subtract)]
        [SerializeField] private int _amount = 1;

        [Tooltip("누를 버튼. 비우면 같은 오브젝트의 Button 을 씁니다.")]
        [ShowIf(nameof(_when), Trigger.Click)]
        [SerializeField] private Button _button;

        [Tooltip("켜면 이 오브젝트 자신이 꺼질 때만 실행합니다. 씬 전환·앱 종료·파괴·부모가 꺼질 때는 건너뜁니다. 창을 부모째로 끄는 구조라면 끄세요.")]
        [ShowIf(nameof(_when), Trigger.Disable)]
        [SerializeField] private bool _onlyWhenSelfDisabled = true;

        #endregion

        #region Fields

        private ReddotIdKey _idKey;
        private Button _boundButton;

        #endregion

        #region Unity Messages

        private void Awake()
        {
            if (_when != Trigger.Click)
            {
                return;
            }

            _boundButton = _button != null ? _button : GetComponent<Button>();
            if (_boundButton == null)
            {
                Debug.LogWarning($"[ReddotAction] '{name}' 에 Button 이 없어 클릭으로 실행할 수 없습니다.", this);
                return;
            }

            _boundButton.onClick.AddListener(OnClick);
        }

        private void OnDestroy()
        {
            if (_boundButton != null)
            {
                _boundButton.onClick.RemoveListener(OnClick);
            }
        }

        private void OnEnable()
        {
            if (_when == Trigger.Enable)
            {
                Run();
            }
        }

        private void OnDisable()
        {
            if (_when != Trigger.Disable)
            {
                return;
            }

            //== activeSelf 는 이 오브젝트 자신을 끈 경우에만 false 입니다. 씬 전환·종료·파괴·부모 끄기·컴포넌트 끄기는 true 로 남습니다.
            if (_onlyWhenSelfDisabled && gameObject.activeSelf)
            {
                return;
            }

            Run();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            _amount = Mathf.Max(1, _amount);

            if (_when == Trigger.Click && _button == null && GetComponent<Button>() == null && !Application.isPlaying)
            {
                Debug.LogWarning($"[ReddotAction] '{name}' 은 클릭으로 실행하지만 Button 이 없습니다. Button 을 넣거나 같은 오브젝트에 Button 을 추가하세요.", this);
            }
        }
#endif

        #endregion

        #region Public API

        /// <summary>ID 를 정합니다. Use Id 가 켜져 있을 때 키 뒤에 붙습니다. '켜질 때' 실행이면 ID 가 바뀌는 순간에도 실행합니다.</summary>
        public void SetId(object id)
        {
            OnIdSet(_idKey.SetId(id, false));
        }

        /// <summary>정수 ID 를 정합니다. SetId((object)id) 와 같은 키가 되지만 박싱하지 않습니다. int 도 이 오버로드로 옵니다.</summary>
        public void SetId(long id)
        {
            OnIdSet(_idKey.SetId(id));
        }

        /// <summary>설정한 동작을 지금 실행합니다. UnityEvent 에 연결할 수 있습니다.</summary>
        public void Run()
        {
            string key = _idKey.Resolve(_key, _useId);
            if (key == null)
            {
                return;
            }

            int amount = Mathf.Max(1, _amount);
            switch (_do)
            {
                case Operation.On:
                    ReddotManager.On(key);
                    break;
                case Operation.Off:
                    ReddotManager.Off(key);
                    break;
                case Operation.Add:
                    ReddotManager.Add(key, amount);
                    break;
                case Operation.Subtract:
                    ReddotManager.Subtract(key, amount);
                    break;
                case Operation.Clear:
                    ReddotManager.Clear(key);
                    break;
            }
        }

        #endregion

        #region Private Helpers

        //== 재사용 칸은 먼저 켜고 나중에 ID 를 채우므로, OnEnable 때는 ID 가 없거나 이전 ID 입니다. ID 가 정해지는 순간 실행합니다.
        private void OnIdSet(bool isChanged)
        {
            if (isChanged && _useId && _when == Trigger.Enable && isActiveAndEnabled)
            {
                Run();
            }
        }

        //== 다른 오브젝트의 버튼에 연결했을 때, 이 컴포넌트가 꺼져 있으면 실행하지 않습니다.
        private void OnClick()
        {
            if (isActiveAndEnabled)
            {
                Run();
            }
        }

        #endregion
    }
}
