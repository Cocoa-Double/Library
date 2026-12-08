using System;
using TMPro;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Reddot
{
    /// <summary>
    /// 레드닷 하나를 화면에 보여 주는 컴포넌트입니다. 키만 고르면 ReddotManager 의 개수를 받아 켜지고 꺼집니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Awake 에서 매니저에 등록하고 OnDestroy 에서 풀립니다. 처음부터 씬에 있든, 나중에 비동기로 생성되든, 등록하는 순간 매니저의 현재 개수를 받아 바로 맞춥니다.
    /// 그래서 서버에서 우편을 먼저 받고 우편 UI 를 나중에 열어도 레드닷이 정확합니다. 꺼져 있는 동안에도 등록은 유지되어 개수가 바뀌면 바로 따라가고,
    /// 다시 켜질 때(OnEnable) 한 번 더 현재 개수로 맞춥니다.
    /// </para>
    /// <para>
    /// 주의: 유니티는 한 번도 활성화된 적 없는 오브젝트의 Awake 를 부르지 않습니다. 점 오브젝트 자체를 꺼 둔 채 프리팹에 저장하면 등록되지 않습니다.
    /// 두 가지 방법 중 하나를 쓰세요.
    /// 1) 점 오브젝트를 켠 채로 저장합니다. 등록하자마자 개수가 0 이면 스스로 꺼집니다.
    /// 2) 이 컴포넌트를 항상 켜져 있는 부모(버튼 등)에 붙이고 Target 에 점 오브젝트를 넣습니다. 점은 꺼 둔 채 저장해도 됩니다.
    /// </para>
    /// <para>
    /// 아이템 목록처럼 칸마다 다른 레드닷이면 Use Id 를 켜고, 칸을 채울 때 SetId(itemId) 를 부르세요. 키가 NewItem 이면 NewItem#22 를 보여 줍니다.
    /// 스크롤 재사용 칸에서 SetId 를 다시 부르면 새 ID 로 옮겨 갑니다. SetId 를 부르지 않으면 항상 꺼져 있습니다.
    /// </para>
    /// <para>
    /// On, Off, Decrease, Clear 는 버튼의 OnClick 같은 UnityEvent 에 바로 연결할 수 있습니다. 클릭 처리만 따로 붙이려면 ReddotAction 을 쓰세요.
    /// </para>
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Cocoa/Lib/Reddot Badge")]
    public sealed class ReddotBadge : MonoBehaviour
    {
        #region Nested Types

        /// <summary>표시 방식.</summary>
        public enum DisplayMode
        {
            /// <summary>개수와 상관없이 점만 보입니다.</summary>
            [InspectorName("점만")]
            Dot,

            /// <summary>점과 함께 개수를 글자로 보여 줍니다.</summary>
            [InspectorName("개수 표시")]
            Count
        }

        #endregion

        #region Serialized Fields

        [Tooltip("보여 줄 레드닷 키. 목록에서 고르세요.")]
        [ReddotKey]
        [SerializeField] private string _key;

        [Tooltip("아이템 칸처럼 칸마다 다른 레드닷일 때만 켜세요. 켜면 코드에서 SetId(아이템ID) 를 불러야 표시되고, 부르지 않으면 항상 꺼져 있습니다.")]
        [SerializeField] private bool _useId;

        [Tooltip("켜고 끌 오브젝트. 비우면 이 오브젝트 자신을 켜고 끕니다. 점 오브젝트를 꺼 둔 채 저장하려면 이 컴포넌트를 부모에 붙이고 여기에 점을 넣으세요.")]
        [SerializeField] private GameObject _target;

        [Tooltip("점만 보여 줄지, 개수도 글자로 보여 줄지.")]
        [SerializeField] private DisplayMode _displayMode = DisplayMode.Dot;

        [Tooltip("개수를 쓸 글자. 개수 표시 방식에서 필요합니다.")]
        [ShowIf(nameof(_displayMode), DisplayMode.Count)]
        [SerializeField] private TMP_Text _label;

        [Tooltip("이 값을 넘으면 99+ 처럼 보여 줍니다. 1 이상.")]
        [ShowIf(nameof(_displayMode), DisplayMode.Count)]
        [SerializeField] private int _maxCount = 99;

        #endregion

        #region Fields

        private IDisposable _subscription;
        private string _boundKey;
        private object _id;
        private int _count;
        private bool _isAwake;

        #endregion

        #region Properties

        /// <summary>지금 보여 주는 레드닷 키. ID 를 쓰면 "NewItem#22" 처럼 ID 가 붙어 있습니다. 아직 없으면 null.</summary>
        public string BoundKey
        {
            get { return _boundKey; }
        }

        /// <summary>지금 보여 주는 개수.</summary>
        public int Count
        {
            get { return _count; }
        }

        /// <summary>켜져 있는지.</summary>
        public bool IsOn
        {
            get { return _count > 0; }
        }

        #endregion

        #region Unity Messages

        private void Awake()
        {
            _isAwake = true;
            Bind();
        }

        //== 꺼져 있는 동안에도 등록은 유지되지만, 다른 코드나 애니메이션이 점을 건드렸을 수 있어 켜질 때 한 번 더 맞춥니다.
        private void OnEnable()
        {
            if (_isAwake && _boundKey != null)
            {
                Apply(ReddotManager.GetCount(_boundKey));
            }
        }

        private void OnDestroy()
        {
            //== 파괴된 뒤 늦게 온 SetId 가 다시 등록해 구독이 남지 않게 합니다.
            _isAwake = false;
            Unbind();
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            _maxCount = Mathf.Max(1, _maxCount);

            //== 프리팹 에셋에 꺼진 채 저장된 경우도 잡도록 씬 오브젝트와 프리팹 에셋 모두 검사합니다.
            bool isAuthored = gameObject.scene.IsValid() || UnityEditor.PrefabUtility.IsPartOfPrefabAsset(this);
            bool targetsSelf = _target == null || _target == gameObject;
            if (targetsSelf && !gameObject.activeSelf && !Application.isPlaying && isAuthored)
            {
                Debug.LogWarning($"[ReddotBadge] '{name}' 은 꺼진 상태로 저장되어 Awake 가 불리지 않아 등록되지 않습니다. 켠 채로 두거나, 부모에 붙이고 Target 을 지정하세요.", this);
            }
        }
#endif

        #endregion

        #region Public API

        /// <summary>보여 줄 키를 바꿉니다. 코드로 생성한 칸에서 씁니다.</summary>
        public void SetKey(string key)
        {
            _key = key;
            Rebind();
        }

        /// <summary>ID 를 정합니다. Use Id 가 켜져 있을 때 키 뒤에 붙습니다. 예: SetId(22) → NewItem#22. null 이면 꺼집니다.</summary>
        public void SetId(object id)
        {
            _id = id;
            Rebind();
        }

        /// <summary>이 레드닷을 켭니다.</summary>
        public void On()
        {
            if (_boundKey != null)
            {
                ReddotManager.On(_boundKey);
            }
        }

        /// <summary>이 레드닷의 자기 개수를 0 으로 만듭니다. 아래 레드닷은 그대로입니다.</summary>
        public void Off()
        {
            if (_boundKey != null)
            {
                ReddotManager.Off(_boundKey);
            }
        }

        /// <summary>
        /// 이 레드닷의 자기 개수를 1 줄입니다. 우편 하나를 읽었을 때처럼 씁니다.
        /// 아래 레드닷 때문에 켜진 부모(Inventory 등)는 줄어들지 않으니 그럴 때는 Clear 를 쓰세요.
        /// </summary>
        public void Decrease()
        {
            if (_boundKey != null)
            {
                ReddotManager.Subtract(_boundKey);
            }
        }

        /// <summary>이 레드닷과 그 아래 모든 레드닷을 끕니다. 인벤토리를 닫을 때처럼 씁니다.</summary>
        public void Clear()
        {
            if (_boundKey != null)
            {
                ReddotManager.Clear(_boundKey);
            }
        }

        #endregion

        #region Private Helpers

        private void Rebind()
        {
            //== Awake 전에 SetId 가 불리면 Awake 에서 한 번에 등록합니다.
            if (_isAwake)
            {
                Bind();
            }
        }

        private void Bind()
        {
            string key = ResolveKey();
            if (key == _boundKey && _subscription != null)
            {
                return;
            }

            Unbind();
            _boundKey = key;
            if (key == null)
            {
                Apply(0);
                return;
            }

            //== 구독을 먼저 저장한 뒤 표시합니다. 표시 도중(점이 켜지며 다른 스크립트가 SetId 를 부르는 경우) 다시 Bind 되어도
            //== 이전 구독을 정확히 풀 수 있게 하기 위해서입니다.
            _subscription = ReddotManager.Subscribe(key, Apply, false);
            Apply(ReddotManager.GetCount(key));
        }

        private void Unbind()
        {
            _subscription?.Dispose();
            _subscription = null;
            _boundKey = null;
        }

        private string ResolveKey()
        {
            if (string.IsNullOrEmpty(_key))
            {
                return null;
            }

            if (!_useId)
            {
                return _key;
            }

            return _id == null ? null : ReddotManager.Key(_key, _id);
        }

        private void Apply(int count)
        {
            //== 파괴된 뒤 늦게 온 알림은 무시합니다.
            if (this == null)
            {
                return;
            }

            _count = count;
            GameObject target = _target != null ? _target : gameObject;
            bool isOn = count > 0;
            if (target.activeSelf != isOn)
            {
                target.SetActive(isOn);
            }

            if (_displayMode == DisplayMode.Count && _label != null)
            {
                int max = Mathf.Max(1, _maxCount);
                _label.text = count > max ? max + "+" : count.ToString();
            }
        }

        #endregion
    }
}
