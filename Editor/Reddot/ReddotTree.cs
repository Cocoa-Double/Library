using System;
using System.Collections.Generic;

using Cocoa.Lib.Reddot;

namespace Cocoa.Lib.Editor.Reddot
{
    /// <summary>
    /// 레드닷 관계 트리 한 장(루트, 자식, 부모)입니다. 플레이 중에는 매니저에서, 아니면 목록 에셋에서 만들어 디버거 창과 목록 인스펙터가 함께 씁니다.
    /// </summary>
    /// <remarks>
    /// 만든 뒤에는 바뀌지 않으므로, 그릴 때마다 매니저나 목록에 다시 묻지 않고 한 번 만든 것을 씁니다.
    /// 모든 순회는 같은 경로에 다시 나오는 키(목록의 순환)를 건너뛰어 끝이 납니다.
    /// </remarks>
    internal sealed class ReddotTree
    {
        #region Static Fields

        private static readonly List<string> Empty = new List<string>();

        #endregion

        #region Fields

        private readonly List<string> _roots;
        private readonly Dictionary<string, List<string>> _children;
        private readonly Dictionary<string, List<string>> _parents;
        //== 순회용과 검색용 경로 표시. 순회 중(visit 안)에 검색을 불러도 서로 건드리지 않게 따로 둡니다.
        private readonly HashSet<string> _walkVisiting = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _matchVisiting = new HashSet<string>(StringComparer.Ordinal);

        //== 검색어별 "아래에 맞는 키가 있는지" 기억. 검색어가 바뀌면 비웁니다.
        private readonly Dictionary<string, bool> _matchCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        private string _matchSearch;

        #endregion

        #region Properties

        /// <summary>맨 위 레드닷들. 목록에서 만든 트리는 순환에만 걸린 키도 맨 위에 둡니다.</summary>
        public IReadOnlyList<string> Roots
        {
            get { return _roots; }
        }

        /// <summary>설명을 찾을 목록. 없으면 null.</summary>
        public ReddotRegistry Registry { get; }

        #endregion

        #region Constructors

        private ReddotTree(ReddotRegistry registry, List<string> roots, Dictionary<string, List<string>> children, Dictionary<string, List<string>> parents)
        {
            Registry = registry;
            _roots = roots;
            _children = children;
            _parents = parents;
        }

        #endregion

        #region Public API - Build

        /// <summary>플레이 중인 매니저의 지금 관계로 만듭니다.</summary>
        public static ReddotTree FromRuntime()
        {
            List<string> roots = ReddotManager.GetRoots();
            Dictionary<string, List<string>> children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            Dictionary<string, List<string>> parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            Stack<string> pending = new Stack<string>(roots);
            while (pending.Count > 0)
            {
                string key = pending.Pop();
                if (children.ContainsKey(key))
                {
                    continue;
                }

                List<string> childKeys = ReddotManager.GetChildren(key);
                children.Add(key, childKeys);
                parents.Add(key, ReddotManager.GetParents(key));
                for (int i = 0; i < childKeys.Count; i++)
                {
                    pending.Push(childKeys[i]);
                }
            }

            return new ReddotTree(ReddotManager.Registry, roots, children, parents);
        }

        /// <summary>목록 에셋의 관계로 만듭니다. 부모는 비어 있지 않은 칸만 적힌 순서대로 둡니다.</summary>
        public static ReddotTree FromRegistry(ReddotRegistry registry)
        {
            List<string> roots = new List<string>();
            Dictionary<string, List<string>> children = ReddotEditorUtility.BuildChildren(registry, roots);
            Dictionary<string, List<string>> parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (registry != null)
            {
                foreach (string key in children.Keys)
                {
                    ReddotRegistry.Entry entry = registry.Find(key);
                    if (entry == null || entry.parents == null)
                    {
                        continue;
                    }

                    List<string> list = new List<string>(entry.parents.Count);
                    foreach (string parent in entry.parents)
                    {
                        if (!string.IsNullOrEmpty(parent))
                        {
                            list.Add(parent);
                        }
                    }

                    parents.Add(key, list);
                }
            }

            return new ReddotTree(registry, roots, children, parents);
        }

        /// <summary>
        /// 목록의 키와 부모 칸으로 만든 값입니다. 값이 같으면 목록에서 만든 트리를 다시 써도 됩니다(할당 없이 그릴 때마다 확인).
        /// </summary>
        public static int ComputeSignature(ReddotRegistry registry)
        {
            if (registry == null)
            {
                return 0;
            }

            unchecked
            {
                int hash = registry.GetInstanceID();
                IReadOnlyList<ReddotRegistry.Entry> entries = registry.Entries;
                hash = hash * 31 + entries.Count;
                for (int i = 0; i < entries.Count; i++)
                {
                    ReddotRegistry.Entry entry = entries[i];
                    if (entry == null)
                    {
                        hash = hash * 31 + 1;
                        continue;
                    }

                    hash = hash * 31 + (entry.key != null ? entry.key.GetHashCode() : 0);
                    hash = hash * 31 + (entry.description != null ? entry.description.GetHashCode() : 0);
                    if (entry.parents == null)
                    {
                        continue;
                    }

                    hash = hash * 31 + entry.parents.Count;
                    for (int p = 0; p < entry.parents.Count; p++)
                    {
                        string parent = entry.parents[p];
                        hash = hash * 31 + (parent != null ? parent.GetHashCode() : 0);
                    }
                }

                return hash;
            }
        }

        #endregion

        #region Public API - Query

        /// <summary>바로 아래 레드닷들(정렬됨). 없으면 빈 목록.</summary>
        public IReadOnlyList<string> GetChildren(string key)
        {
            return key != null && _children.TryGetValue(key, out List<string> list) ? list : Empty;
        }

        /// <summary>바로 위 부모들. 없으면 빈 목록.</summary>
        public IReadOnlyList<string> GetParents(string key)
        {
            return key != null && _parents.TryGetValue(key, out List<string> list) ? list : Empty;
        }

        /// <summary>key 자신이나 그 아래 어딘가의 키에 search 가 들어 있는지(대소문자 무시). 검색어마다 결과를 기억해 그릴 때마다 다시 훑지 않습니다.</summary>
        public bool SubtreeMatches(string key, string search)
        {
            if (string.IsNullOrEmpty(search))
            {
                return true;
            }

            if (!string.Equals(search, _matchSearch, StringComparison.Ordinal))
            {
                _matchCache.Clear();
                _matchSearch = search;
            }

            _matchVisiting.Clear();
            bool isPartial = false;
            return Matches(key, search, ref isPartial);
        }

        /// <summary>
        /// 루트부터 깊이 우선으로 돌며 자리마다 visit(key, depth, pathId) 를 부릅니다. pathId 는 루트부터의 경로("A/B/C")입니다.
        /// visit 이 false 를 돌려주면 그 아래로 내려가지 않습니다. 지금 경로에 이미 있는 키(순환)는 건너뜁니다.
        /// </summary>
        public void Walk(Func<string, int, string, bool> visit)
        {
            _walkVisiting.Clear();
            for (int i = 0; i < _roots.Count; i++)
            {
                WalkNode(_roots[i], 0, _roots[i], visit);
            }
        }

        #endregion

        #region Private Helpers

        private void WalkNode(string key, int depth, string pathId, Func<string, int, string, bool> visit)
        {
            if (!_walkVisiting.Add(key))
            {
                return;
            }

            if (visit(key, depth, pathId))
            {
                IReadOnlyList<string> children = GetChildren(key);
                for (int i = 0; i < children.Count; i++)
                {
                    WalkNode(children[i], depth + 1, pathId + "/" + children[i], visit);
                }
            }

            _walkVisiting.Remove(key);
        }

        //== 순환 때문에 지금 경로의 키를 건너뛴 결과는 다른 경로에서 보면 달라질 수 있어 기억하지 않습니다(isPartial).
        private bool Matches(string key, string search, ref bool isPartial)
        {
            if (_matchCache.TryGetValue(key, out bool cached))
            {
                return cached;
            }

            if (!_matchVisiting.Add(key))
            {
                isPartial = true;
                return false;
            }

            bool childPartial = false;
            bool result = key.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
            if (!result)
            {
                IReadOnlyList<string> children = GetChildren(key);
                for (int i = 0; i < children.Count && !result; i++)
                {
                    result = Matches(children[i], search, ref childPartial);
                }
            }

            _matchVisiting.Remove(key);
            if (result || !childPartial)
            {
                _matchCache[key] = result;
            }
            else
            {
                isPartial = true;
            }

            return result;
        }

        #endregion
    }
}
