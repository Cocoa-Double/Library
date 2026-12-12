using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cocoa.Lib.Reddot
{
    /// <summary>
    /// 게임에서 쓰는 레드닷 목록과 그 부모 관계입니다. ReddotManager 가 이 목록으로 개수를 어디까지 올릴지 압니다.
    /// </summary>
    /// <remarks>
    /// 키마다 부모 키를 적습니다. 예: NewItem 의 부모는 Inventory, Inventory 의 부모는 Hamburger. 맨 위 레드닷(Hamburger)도 부모 없이 항목으로 추가합니다.
    /// 그러면 NewItem 이 켜질 때 Inventory 와 Hamburger 의 개수도 함께 오릅니다. 부모는 여러 개를 적을 수 있습니다.
    /// <para>
    /// 관계를 컴포넌트가 아니라 이 목록에 두는 이유는, 인벤토리 UI 가 아직 생성되지 않았어도 아이템 레드닷을 켜는 순간 햄버거 메뉴까지 올라가야 하기 때문입니다.
    /// 게임이 시작될 때 매니저가 전체 구조를 알고 있어야 합니다.
    /// </para>
    /// <para>
    /// Resources 폴더에 "ReddotRegistry" 이름으로 두면 매니저가 처음 쓰일 때 자동으로 읽습니다. 다른 곳에 두면 ReddotManager.Initialize 로 넘기세요.
    /// 문자열 키로 저장하므로 enum 처럼 순서를 바꿔도 프리팹이 깨지지 않습니다.
    /// </para>
    /// </remarks>
    [CreateAssetMenu(fileName = "ReddotRegistry", menuName = "Cocoa/Lib/Reddot Registry", order = 200)]
    public sealed class ReddotRegistry : ScriptableObject
    {
        #region Nested Types

        /// <summary>레드닷 하나와 그 부모, 설명.</summary>
        [Serializable]
        public sealed class Entry
        {
            [Tooltip("레드닷 키. 예: NewItem, Inventory, Hamburger, Mail")]
            public string key;

            [Tooltip("이 레드닷이 켜지면 함께 개수가 오를 부모 키.")]
            [ReddotKey]
            public List<string> parents = new List<string>();

            [Tooltip("무엇의 레드닷인지. 인스펙터와 디버거에 함께 보입니다. 예: 인벤토리 > 새 아이템")]
            public string description;
        }

        #endregion

        #region Constants

        /// <summary>Resources 에서 자동으로 읽을 때 쓰는 이름.</summary>
        public const string ResourcesName = "ReddotRegistry";

        #endregion

        #region Serialized Fields

        [SerializeField] private List<Entry> _entries = new List<Entry>();

        #endregion

        #region Fields

        //== 키 -> 항목. 실행 중에는 ReddotManager 가 ID 레드닷을 끌 때마다 Find 를 부르므로 처음 찾을 때 한 번 만들어 둡니다.
        //== 같은 키가 여럿이면 앞의 항목을 남겨, 앞에서부터 찾던 동작과 같게 합니다.
        [NonSerialized] private Dictionary<string, Entry> _entryByKey;

        #endregion

        #region Properties

        /// <summary>적어 둔 레드닷과 부모.</summary>
        public IReadOnlyList<Entry> Entries
        {
            get { return _entries; }
        }

        #endregion

        #region Public API

        /// <summary>키가 목록의 항목으로 있는지. 부모 칸에만 적힌 키는 없는 것으로 봅니다(맨 위 레드닷도 항목으로 추가하세요).</summary>
        public bool Contains(string key)
        {
            return Find(key) != null;
        }

        /// <summary>키의 설명. 없으면 빈 문자열.</summary>
        public string GetDescription(string key)
        {
            Entry entry = Find(key);
            return entry != null && entry.description != null ? entry.description : string.Empty;
        }

        /// <summary>키의 항목. 없으면 null.</summary>
        public Entry Find(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }

#if UNITY_EDITOR
            //== 에디터에서 편집 중일 때는 항목이 직렬화 경로로 바뀌므로 캐시를 거치지 않고 매번 찾습니다.
            if (!Application.isPlaying)
            {
                return FindLinear(key);
            }
#endif

            if (_entryByKey == null)
            {
                BuildCache();
            }

            return _entryByKey.TryGetValue(key, out Entry found) ? found : null;
        }

        /// <summary>
        /// 키에서 위로 올라가는 부모 사슬을 "NewItem → Inventory → Hamburger" 처럼 만듭니다. 부모가 여럿이면 갈래를 쉼표로 나눕니다.
        /// 인스펙터 툴팁에 씁니다.
        /// </summary>
        public string DescribeChain(string key)
        {
            List<string> chains = new List<string>();
            CollectChains(key, key, new HashSet<string>(), chains);
            return chains.Count == 0 ? key : string.Join(", ", chains);
        }

        #endregion

        #region Unity Messages

        private void OnEnable()
        {
            _entryByKey = null;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            //== 인스펙터나 Undo 로 항목이 바뀌면 다음 Find 에서 다시 만듭니다.
            _entryByKey = null;
        }
#endif

        #endregion

        #region Private Helpers

        private void BuildCache()
        {
            Dictionary<string, Entry> entryByKey = new Dictionary<string, Entry>(_entries != null ? _entries.Count : 0, StringComparer.Ordinal);
            if (_entries != null)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    Entry entry = _entries[i];
                    if (entry != null && !string.IsNullOrEmpty(entry.key) && !entryByKey.ContainsKey(entry.key))
                    {
                        entryByKey.Add(entry.key, entry);
                    }
                }
            }

            _entryByKey = entryByKey;
        }

        private Entry FindLinear(string key)
        {
            if (_entries == null)
            {
                return null;
            }

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (entry != null && string.Equals(entry.key, key, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            return null;
        }

        private void CollectChains(string key, string prefix, HashSet<string> visiting, List<string> chains)
        {
            Entry entry = Find(key);
            if (entry == null || entry.parents == null || entry.parents.Count == 0 || !visiting.Add(key))
            {
                chains.Add(prefix);
                return;
            }

            for (int i = 0; i < entry.parents.Count; i++)
            {
                string parent = entry.parents[i];
                if (!string.IsNullOrEmpty(parent))
                {
                    CollectChains(parent, prefix + " → " + parent, visiting, chains);
                }
            }

            visiting.Remove(key);
        }

        #endregion
    }
}
