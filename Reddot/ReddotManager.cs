using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Reddot
{
    /// <summary>
    /// 레드닷을 총괄하는 매니저입니다. 레드닷을 켜고 끄고 개수를 바꾸면, 레드닷 목록(ReddotRegistry)의 부모 관계를 따라 위로 개수가 함께 바뀝니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// // 목록: NewItem → Inventory → Hamburger, Mail → Hamburger
    /// ReddotManager.On("NewItem", 22);     // 22번 아이템: NewItem#22 = 1 → NewItem 1, Inventory 1, Hamburger 1
    /// ReddotManager.SetCount("Mail", 3);   // 우편 3통 → Mail 3, Hamburger 4
    /// ReddotManager.Subtract("Mail");      // 우편 하나 읽음 → Mail 2, Hamburger 3
    /// ReddotManager.Off("NewItem", 22);    // 22번 아이템 확인 → NewItem 0, Inventory 0, Hamburger 2
    /// ReddotManager.Clear("Inventory");    // 인벤토리를 닫음 → 인벤토리 아래 레드닷 전부 0, 햄버거에서 그만큼 빠짐
    /// </code>
    /// <para>
    /// 각 레드닷은 자기 개수와, 자기 + 아래 모든 레드닷 개수의 합(Count)을 가집니다. 화면에는 Count 를 씁니다.
    /// 같은 아이템이 여러 갈래로 한 부모에 닿아도(NewItem 의 부모가 Inventory 와 Hamburger 둘 다이고, Inventory 의 부모도 Hamburger) 그 부모에는 한 번만 셉니다.
    /// </para>
    /// <para>
    /// 아이템 번호처럼 실행 중에 정해지는 레드닷은 On("NewItem", 22) 처럼 ID 를 붙입니다. 내부 키는 "NewItem#22" 이고 부모는 NewItem 입니다.
    /// 상태는 매니저가 들고 있으므로, 레드닷 컴포넌트(ReddotBadge)가 아직 없어도 개수는 정확히 쌓이고, 나중에 컴포넌트가 생겨 등록하는 순간 현재 상태를 받아 표시합니다.
    /// </para>
    /// <para>
    /// 레드닷 목록은 Resources/ReddotRegistry 에 두면 처음 쓰일 때 자동으로 읽고, 다른 곳에 두면 Initialize 로 넘기세요. 코드로 관계를 더하려면 Link 를 씁니다.
    /// 목록에 없는 키를 쓰면 에디터와 개발 빌드에서 키마다 한 번 경고합니다. 메인 스레드에서만 다루세요(다른 스레드에서 쓰면 거부하고 오류를 남깁니다).
    /// </para>
    /// </remarks>
    public static class ReddotManager
    {
        #region Nested Types

        private sealed class Node
        {
            public readonly string Key;
            public readonly List<Node> Parents = new List<Node>();
            public readonly List<Node> Children = new List<Node>();
            public int SelfCount;
            public int Count;

            //== 부모를 따라 닿는 모든 조상. 같은 조상이 두 번 들어가지 않습니다. 관계가 바뀌면 비웁니다.
            public List<Node> Ancestors;

            public Node(string key)
            {
                Key = key;
            }
        }

        //== 구독을 풀면 바로 꺼집니다. 알림 도중 풀린 구독자가 같은 알림의 남은 차례에서 불리지 않게 합니다.
        private sealed class Subscription : IDisposable
        {
            private string _key;
            private readonly Action<int> _handler;
            private readonly int _generation;

            public Subscription(string key, Action<int> handler, int generation)
            {
                _key = key;
                _handler = handler;
                _generation = generation;
                Wrapper = Invoke;
            }

            public Action<int> Wrapper { get; }

            public void Dispose()
            {
                if (_key == null)
                {
                    return;
                }

                string key = _key;
                _key = null;

                //== 도메인 리로드를 끈 에디터에서 이전 플레이의 구독 해제가 새 상태를 건드리지 않게 합니다.
                if (_generation == _stateGeneration)
                {
                    Unsubscribe(key, Wrapper);
                }
            }

            private void Invoke(int count)
            {
                if (_key != null)
                {
                    _handler(count);
                }
            }
        }

        #endregion

        #region Constants

        /// <summary>
        /// 키와 ID 를 잇는 기호. 예: NewItem#22. 목록의 키에는 쓰지 마세요. ID 는 한 단계만 붙습니다(NewItem#22#3 의 부모는 NewItem 입니다).
        /// </summary>
        public const char IdSeparator = '#';

        #endregion

        #region Static Fields

        private static readonly Dictionary<string, Node> _nodeByKey = new Dictionary<string, Node>();
        private static readonly Dictionary<string, Action<int>> _handlersByKey = new Dictionary<string, Action<int>>();
        private static readonly HashSet<string> _warnedKeys = new HashSet<string>();
        private static readonly List<KeyValuePair<string, string>> _codeLinks = new List<KeyValuePair<string, string>>();
        private static Action<string, int> _changed;
        private static ReddotRegistry _registry;
        private static bool _isInitialized;
        private static int _stateGeneration;
        private static int _mainThreadId;

        #endregion

        #region Properties

        /// <summary>읽어 들인 레드닷 목록. 없으면 null.</summary>
        public static ReddotRegistry Registry
        {
            get
            {
                EnsureInitialized();
                return _registry;
            }
        }

        #endregion

        #region Events

        /// <summary>어느 레드닷이든 합계가 바뀌면 키와 새 합계로 발생합니다. 디버거 창이 씁니다.</summary>
        public static event Action<string, int> Changed
        {
            add { _changed += value; }
            remove { _changed -= value; }
        }

        #endregion

        #region Public API - Setup

        /// <summary>
        /// 레드닷 목록을 읽어 부모 관계를 만듭니다. 다시 부르면 이전 목록의 관계를 버리고 새 목록으로 바꿉니다(Link 로 더한 관계와 ID 관계는 남습니다).
        /// 이미 쌓인 개수는 유지하고 새 관계로 합계를 다시 계산합니다.
        /// </summary>
        public static void Initialize(ReddotRegistry registry)
        {
            _isInitialized = true;
            _registry = registry;

            //== 모든 관계를 지우고 ID 관계 → 코드 관계 → 목록 관계 순으로 다시 잇습니다.
            List<Node> nodes = new List<Node>(_nodeByKey.Values);
            for (int i = 0; i < nodes.Count; i++)
            {
                nodes[i].Parents.Clear();
                nodes[i].Children.Clear();
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                int separator = nodes[i].Key.IndexOf(IdSeparator);
                if (separator > 0)
                {
                    AddEdge(nodes[i], GetOrCreate(nodes[i].Key.Substring(0, separator), false));
                }
            }

            for (int i = 0; i < _codeLinks.Count; i++)
            {
                LinkCore(GetOrCreate(_codeLinks[i].Key, false), _codeLinks[i].Value);
            }

            if (registry != null)
            {
                for (int i = 0; i < registry.Entries.Count; i++)
                {
                    ReddotRegistry.Entry entry = registry.Entries[i];
                    if (entry == null || string.IsNullOrEmpty(entry.key))
                    {
                        continue;
                    }

                    Node node = GetOrCreate(entry.key, false);
                    if (entry.parents == null)
                    {
                        continue;
                    }

                    for (int p = 0; p < entry.parents.Count; p++)
                    {
                        LinkCore(node, entry.parents[p]);
                    }
                }
            }

            InvalidateAncestors();
            Recalculate();

            //== 목록보다 먼저 쓰인 키도 오타라면 알 수 있게 다시 확인합니다.
            foreach (string key in new List<string>(_nodeByKey.Keys))
            {
                WarnIfUnknown(key);
            }
        }

        /// <summary>코드로 부모 관계를 더합니다. 목록에 적지 않은 관계가 필요할 때 씁니다. 순환이 생기면 거부합니다.</summary>
        public static void Link(string child, params string[] parents)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(child, false);
            if (node == null || parents == null)
            {
                return;
            }

            for (int i = 0; i < parents.Length; i++)
            {
                LinkCore(node, parents[i]);

                //== 목록에 이미 있는 관계라도 기억해 둬야, 다른 목록으로 Initialize 하거나 ID 레드닷을 다시 만들 때 남습니다.
                KeyValuePair<string, string> pair = new KeyValuePair<string, string>(child, parents[i]);
                if (!string.IsNullOrEmpty(parents[i]) && _nodeByKey.TryGetValue(parents[i], out Node parent) && node.Parents.Contains(parent) && !_codeLinks.Contains(pair))
                {
                    _codeLinks.Add(pair);
                }
            }

            Recalculate();
        }

        /// <summary>
        /// 실행 중에 정해지는 레드닷의 키를 만듭니다. 예: Key("NewItem", 22) → "NewItem#22"
        /// 22, 22L, "22" 는 같은 키가 됩니다. 숫자는 기기 언어 설정과 상관없이 같은 글자로 바뀌고, enum 은 이름(Sword)으로 붙습니다.
        /// </summary>
        public static string Key(string key, object id)
        {
            if (id == null)
            {
                return key;
            }

            string text = id is IFormattable formattable && !(id is Enum) ? formattable.ToString(null, CultureInfo.InvariantCulture) : id.ToString();
            return key + IdSeparator + text;
        }

        #endregion

        #region Public API - Write

        /// <summary>
        /// 레드닷을 켭니다. 꺼져 있으면 자기 개수가 1 이 되고, 이미 켜져 있으면 쌓인 개수를 그대로 둡니다. 여러 번 불러도 같습니다.
        /// 서버가 준 개수를 맞출 때는 SetCount, 하나씩 도착할 때는 Add 를 쓰세요.
        /// </summary>
        public static void On(string key)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true);
            if (node != null)
            {
                ApplySelfCount(node, Math.Max(node.SelfCount, 1));
            }
        }

        /// <summary>ID 가 붙은 레드닷을 켭니다. 예: On("NewItem", 22)</summary>
        public static void On(string key, object id)
        {
            On(Key(key, id));
        }

        /// <summary>
        /// 레드닷의 자기 개수를 0 으로 만듭니다. 아래 레드닷은 그대로입니다.
        /// Inventory 처럼 아래 레드닷 때문에 켜진 부모는 Off 로 꺼지지 않습니다. 묶음 전체를 끄려면 Clear 를 쓰세요.
        /// </summary>
        public static void Off(string key)
        {
            SetCount(key, 0);
        }

        /// <summary>ID 가 붙은 레드닷을 끕니다.</summary>
        public static void Off(string key, object id)
        {
            SetCount(Key(key, id), 0);
        }

        /// <summary>자기 개수를 정합니다. 서버가 준 개수를 그대로 맞출 때 씁니다. 0 보다 작으면 0 으로 봅니다.</summary>
        public static void SetCount(string key, int count)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true);
            if (node == null)
            {
                return;
            }

            WarnIfOnlyChildren(node, count);
            ApplySelfCount(node, Math.Max(0, count));
        }

        /// <summary>자기 개수에 더합니다. 우편이 한 통씩 도착할 때처럼 씁니다.</summary>
        public static void Add(string key, int amount = 1)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true);
            if (node == null)
            {
                return;
            }

            //== 아주 큰 수를 더해도 넘쳐서 음수(→ 0)가 되지 않게 long 으로 계산합니다.
            long next = Math.Max(0L, Math.Min(int.MaxValue, (long)node.SelfCount + amount));
            WarnIfOnlyChildren(node, (int)next);
            ApplySelfCount(node, (int)next);
        }

        /// <summary>
        /// 자기 개수에서 뺍니다. 0 아래로는 내려가지 않습니다.
        /// 자기 개수만 줄이므로, 아래 레드닷 때문에 켜진 부모(Inventory 등)에 쓰면 바뀌지 않습니다. 그럴 때는 Clear 를 쓰세요.
        /// </summary>
        public static void Subtract(string key, int amount = 1)
        {
            Add(key, -amount);
        }

        /// <summary>
        /// 레드닷과 그 아래 모든 레드닷의 자기 개수를 0 으로 만듭니다. 인벤토리를 닫을 때처럼 묶음 전체를 확인 처리할 때 씁니다.
        /// 부모에서는 그만큼 빠집니다.
        /// </summary>
        public static void Clear(string key)
        {
            if (!BeginWrite())
            {
                return;
            }

            if (!_nodeByKey.TryGetValue(key ?? string.Empty, out Node node))
            {
                //== 켜진 적 없는 키는 지울 것이 없지만, 오타라면 알 수 있게 경고합니다.
                WarnIfUnknown(key);
                return;
            }

            List<Node> targets = new List<Node>();
            CollectDescendants(node, new HashSet<Node>(), targets);
            ClearNodes(targets);
        }

        /// <summary>모든 레드닷의 개수를 0 으로 만듭니다. 계정을 바꿀 때 씁니다. 관계와 구독은 남깁니다.</summary>
        public static void ClearAll()
        {
            if (!BeginWrite())
            {
                return;
            }

            ClearNodes(new List<Node>(_nodeByKey.Values));
        }

        #endregion

        #region Public API - Read

        /// <summary>자기 + 아래 모든 레드닷의 개수 합. 화면에 보여 줄 값입니다.</summary>
        public static int GetCount(string key)
        {
            return _nodeByKey.TryGetValue(key ?? string.Empty, out Node node) ? node.Count : 0;
        }

        /// <summary>ID 가 붙은 레드닷의 개수 합.</summary>
        public static int GetCount(string key, object id)
        {
            return GetCount(Key(key, id));
        }

        /// <summary>자기 개수. 아래 레드닷은 더하지 않습니다.</summary>
        public static int GetSelfCount(string key)
        {
            return _nodeByKey.TryGetValue(key ?? string.Empty, out Node node) ? node.SelfCount : 0;
        }

        /// <summary>레드닷이 켜져 있는지. 합계가 0 보다 크면 true.</summary>
        public static bool IsOn(string key)
        {
            return GetCount(key) > 0;
        }

        /// <summary>ID 가 붙은 레드닷이 켜져 있는지.</summary>
        public static bool IsOn(string key, object id)
        {
            return GetCount(Key(key, id)) > 0;
        }

        /// <summary>부모가 없는 맨 위 레드닷들. 디버거가 씁니다.</summary>
        public static List<string> GetRoots()
        {
            EnsureInitialized();
            List<string> roots = new List<string>();
            foreach (Node node in _nodeByKey.Values)
            {
                if (node.Parents.Count == 0)
                {
                    roots.Add(node.Key);
                }
            }

            roots.Sort(StringComparer.Ordinal);
            return roots;
        }

        /// <summary>바로 아래 레드닷들.</summary>
        public static List<string> GetChildren(string key)
        {
            List<string> result = new List<string>();
            if (_nodeByKey.TryGetValue(key ?? string.Empty, out Node node))
            {
                for (int i = 0; i < node.Children.Count; i++)
                {
                    result.Add(node.Children[i].Key);
                }

                result.Sort(StringComparer.Ordinal);
            }

            return result;
        }

        /// <summary>바로 위 부모들.</summary>
        public static List<string> GetParents(string key)
        {
            List<string> result = new List<string>();
            if (_nodeByKey.TryGetValue(key ?? string.Empty, out Node node))
            {
                for (int i = 0; i < node.Parents.Count; i++)
                {
                    result.Add(node.Parents[i].Key);
                }
            }

            return result;
        }

        #endregion

        #region Public API - Subscribe

        /// <summary>레드닷의 합계가 바뀔 때마다 handler 를 부릅니다. 돌려받은 객체를 Dispose 하면 풀립니다. ReddotBadge 가 씁니다.</summary>
        /// <param name="invokeImmediately">true 면 지금 합계로 바로 한 번 부릅니다.</param>
        public static IDisposable Subscribe(string key, Action<int> handler, bool invokeImmediately = true)
        {
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            if (!BeginWrite())
            {
                return new Subscription(null, handler, _stateGeneration);
            }

            key = key ?? string.Empty;

            //== 아직 아무도 쓰지 않은 키라도 구독하는 순간 노드를 만들어, 목록의 관계를 따라 합계가 들어오게 합니다.
            GetOrCreate(key, true);

            Subscription subscription = new Subscription(key, handler, _stateGeneration);
            _handlersByKey.TryGetValue(key, out Action<int> handlers);
            _handlersByKey[key] = handlers + subscription.Wrapper;

            if (invokeImmediately)
            {
                InvokeSafely(subscription.Wrapper, key, GetCount(key));
            }

            return subscription;
        }

        #endregion

        #region Private Helpers - Structure

        private static void EnsureInitialized()
        {
            if (_isInitialized)
            {
                return;
            }

            //== 다른 스레드에서 Resources.Load 가 실패해도 다음에 메인 스레드에서 다시 읽도록, 읽은 뒤에 표시합니다.
            ReddotRegistry registry = Resources.Load<ReddotRegistry>(ReddotRegistry.ResourcesName);
            _isInitialized = true;
            if (registry != null)
            {
                Initialize(registry);
            }
        }

        //== 쓰기 전에 목록을 읽고, 메인 스레드가 아니면 거부합니다. 서버 콜백이 다른 스레드에서 오면 내부 상태와 화면이 어긋나기 때문입니다.
        private static bool BeginWrite()
        {
            if (_mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                Log.Error("[ReddotManager] 메인 스레드가 아닌 곳에서 불렸습니다. 서버 콜백이라면 메인 스레드로 넘긴 뒤 부르세요(UniTask.SwitchToMainThread 등).", LogColor.Red);
                return false;
            }

            EnsureInitialized();
            return true;
        }

        private static Node GetOrCreate(string key, bool warnIfUnknown)
        {
            if (string.IsNullOrEmpty(key))
            {
                Log.Warning("[ReddotManager] 빈 키는 쓸 수 없습니다.", LogColor.Yellow);
                return null;
            }

            if (_nodeByKey.TryGetValue(key, out Node node))
            {
                return node;
            }

            node = new Node(key);
            _nodeByKey.Add(key, node);

            //== "NewItem#22" 는 NewItem 의 자식입니다.
            int separator = key.IndexOf(IdSeparator);
            if (separator > 0)
            {
                Node baseNode = GetOrCreate(key.Substring(0, separator), warnIfUnknown);

                //== 새 ID 레드닷은 자식이 없어 다른 레드닷의 조상 목록이 바뀌지 않으므로 전체 캐시를 비우지 않습니다.
                node.Parents.Add(baseNode);
                baseNode.Children.Add(node);
            }
            else if (warnIfUnknown)
            {
                WarnIfUnknown(key);
            }

            return node;
        }

        //== 새로 이었으면 true.
        private static bool LinkCore(Node child, string parentKey)
        {
            if (child == null || string.IsNullOrEmpty(parentKey))
            {
                return false;
            }

            Node parent = GetOrCreate(parentKey, false);
            if (parent == null || child.Parents.Contains(parent))
            {
                return false;
            }

            //== 부모가 이미 자식의 아래에 있으면 순환이라 개수가 끝없이 오르므로 거부합니다.
            if (parent == child || IsDescendant(child, parent))
            {
                Log.Error($"[ReddotManager] '{child.Key}' → '{parent.Key}' 를 이으면 순환이 생겨 무시합니다.", LogColor.Red);
                return false;
            }

            AddEdge(child, parent);
            return true;
        }

        private static void AddEdge(Node child, Node parent)
        {
            child.Parents.Add(parent);
            parent.Children.Add(child);
            InvalidateAncestors();
        }

        private static bool IsDescendant(Node root, Node target)
        {
            List<Node> descendants = new List<Node>();
            CollectDescendants(root, new HashSet<Node>(), descendants);
            return descendants.Contains(target);
        }

        private static void CollectDescendants(Node node, HashSet<Node> visited, List<Node> result)
        {
            if (!visited.Add(node))
            {
                return;
            }

            result.Add(node);
            for (int i = 0; i < node.Children.Count; i++)
            {
                CollectDescendants(node.Children[i], visited, result);
            }
        }

        private static List<Node> GetAncestors(Node node)
        {
            if (node.Ancestors != null)
            {
                return node.Ancestors;
            }

            List<Node> ancestors = new List<Node>();
            HashSet<Node> visited = new HashSet<Node>();
            Stack<Node> stack = new Stack<Node>(node.Parents);
            while (stack.Count > 0)
            {
                Node current = stack.Pop();
                if (!visited.Add(current))
                {
                    continue;
                }

                ancestors.Add(current);
                for (int i = 0; i < current.Parents.Count; i++)
                {
                    stack.Push(current.Parents[i]);
                }
            }

            node.Ancestors = ancestors;
            return ancestors;
        }

        private static void InvalidateAncestors()
        {
            foreach (Node node in _nodeByKey.Values)
            {
                node.Ancestors = null;
            }
        }

        //== 관계가 바뀌면 합계를 처음부터 다시 셉니다. 관계는 자주 바뀌지 않아 단순하게 둡니다.
        private static void Recalculate()
        {
            Dictionary<Node, int> before = new Dictionary<Node, int>(_nodeByKey.Count);
            foreach (Node node in _nodeByKey.Values)
            {
                before[node] = node.Count;
                node.Count = node.SelfCount;
            }

            foreach (Node node in _nodeByKey.Values)
            {
                if (node.SelfCount == 0)
                {
                    continue;
                }

                List<Node> ancestors = GetAncestors(node);
                for (int i = 0; i < ancestors.Count; i++)
                {
                    ancestors[i].Count += node.SelfCount;
                }
            }

            foreach (KeyValuePair<Node, int> pair in before)
            {
                if (pair.Key.Count != pair.Value)
                {
                    Notify(pair.Key);
                }
            }
        }

        #endregion

        #region Private Helpers - Count

        //== 자기 개수를 바꾸고, 그 차이를 자신과 겹치지 않는 모든 조상에 한 번씩 더합니다.
        private static void ApplySelfCount(Node node, int count)
        {
            int delta = count - node.SelfCount;
            if (delta == 0)
            {
                //== Off 로 처음 만들어진 ID 레드닷처럼 바뀐 것이 없어도 남길 필요가 없으면 지웁니다.
                TryRelease(node);
                return;
            }

            node.SelfCount = count;
            node.Count += delta;

            //== 조상 목록 캐시는 만든 뒤 고치지 않고 관계가 바뀌면 새로 만들므로, 알림 도중 관계가 바뀌어도 이번 전파는 지금 목록으로 끝납니다.
            List<Node> ancestors = GetAncestors(node);
            for (int i = 0; i < ancestors.Count; i++)
            {
                ancestors[i].Count += delta;
            }

            Notify(node);
            for (int i = 0; i < ancestors.Count; i++)
            {
                Notify(ancestors[i]);
            }

            TryRelease(node);
        }

        //== 자기 개수를 한꺼번에 0 으로 만들고 합계를 다시 계산해, 바뀐 레드닷마다 알림이 한 번만 가게 합니다.
        private static void ClearNodes(List<Node> targets)
        {
            bool isChanged = false;
            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i].SelfCount != 0)
                {
                    targets[i].SelfCount = 0;
                    isChanged = true;
                }
            }

            if (!isChanged)
            {
                return;
            }

            Recalculate();
            for (int i = 0; i < targets.Count; i++)
            {
                TryRelease(targets[i]);
            }
        }

        //== 꺼져 있고 보는 컴포넌트도 없는 ID 레드닷은 지웁니다. 스크롤로 지나간 아이템 ID 가 계속 쌓이지 않게 합니다.
        private static void TryRelease(Node node)
        {
            if (node.SelfCount != 0 || node.Children.Count != 0 || node.Key.IndexOf(IdSeparator) <= 0 || _handlersByKey.ContainsKey(node.Key))
            {
                return;
            }

            //== Link 나 목록으로 기본 키 말고 다른 부모가 붙은 레드닷은, 다시 만들 때 그 관계를 잃지 않도록 남겨 둡니다.
            if (node.Parents.Count > 1 || (_registry != null && _registry.Find(node.Key) != null))
            {
                return;
            }

            if (!_nodeByKey.TryGetValue(node.Key, out Node current) || current != node)
            {
                return;
            }

            //== 자식이 없는 레드닷이라 다른 레드닷의 조상 목록에는 들어 있지 않아 캐시를 비울 필요가 없습니다.
            for (int i = 0; i < node.Parents.Count; i++)
            {
                node.Parents[i].Children.Remove(node);
            }

            node.Parents.Clear();
            _nodeByKey.Remove(node.Key);
        }

        private static void Notify(Node node)
        {
            //== 알림 도중 지워졌다가 같은 키로 다시 만들어진 레드닷이면, 옛 값을 새 구독자에게 보내지 않습니다.
            if (!_nodeByKey.TryGetValue(node.Key, out Node current) || current != node)
            {
                return;
            }

            if (_handlersByKey.TryGetValue(node.Key, out Action<int> handlers) && handlers != null)
            {
                Delegate[] list = handlers.GetInvocationList();
                for (int i = 0; i < list.Length; i++)
                {
                    InvokeSafely((Action<int>)list[i], node.Key, node.Count);
                }
            }

            Action<string, int> changed = _changed;
            if (changed == null)
            {
                return;
            }

            Delegate[] changedList = changed.GetInvocationList();
            for (int i = 0; i < changedList.Length; i++)
            {
                try
                {
                    ((Action<string, int>)changedList[i]).Invoke(node.Key, node.Count);
                }
                catch (Exception exception)
                {
                    Log.Error($"[ReddotManager] Changed 구독자에서 예외 발생: {exception}", LogColor.Red);
                }
            }
        }

        private static void InvokeSafely(Action<int> handler, string key, int count)
        {
            try
            {
                handler(count);
            }
            catch (Exception exception)
            {
                Log.Error($"[ReddotManager] '{key}' 구독자에서 예외 발생: {exception}", LogColor.Red);
            }
        }

        private static void Unsubscribe(string key, Action<int> handler)
        {
            if (!_handlersByKey.TryGetValue(key, out Action<int> handlers))
            {
                return;
            }

            handlers -= handler;
            if (handlers != null)
            {
                _handlersByKey[key] = handlers;
                return;
            }

            _handlersByKey.Remove(key);
            if (_nodeByKey.TryGetValue(key, out Node node))
            {
                TryRelease(node);
            }
        }

        //== 아래 레드닷 때문에 켜진 부모에 Subtract/Off 를 쓰면 아무 일도 없어 헷갈리므로 한 번 알려 줍니다.
        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private static void WarnIfOnlyChildren(Node node, int next)
        {
            if (node.SelfCount != 0 || next != 0 || node.Count == 0 || !_warnedKeys.Add("children:" + node.Key))
            {
                return;
            }

            Log.Warning($"[ReddotManager] '{node.Key}' 는 자기 개수가 0 이고 아래 레드닷 때문에 켜져 있어 줄어들지 않습니다. 묶음 전체를 끄려면 Clear 를 쓰세요.", LogColor.Yellow);
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private static void WarnIfUnknown(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            int separator = key.IndexOf(IdSeparator);
            if (separator > 0)
            {
                key = key.Substring(0, separator);
            }

            if (_registry == null || _registry.Contains(key) || !_warnedKeys.Add(key))
            {
                return;
            }

            Log.Warning($"[ReddotManager] '{key}' 는 레드닷 목록({_registry.name})에 없어 부모로 올라가지 않습니다. 오타가 아닌지 확인하세요.", LogColor.Yellow);
        }

        #endregion

        #region Initialization

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 개수, 관계, 구독이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _nodeByKey.Clear();
            _handlersByKey.Clear();
            _warnedKeys.Clear();
            _codeLinks.Clear();
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _changed = null;
            _registry = null;
            _isInitialized = false;
            _stateGeneration++;
        }

        #endregion
    }
}
