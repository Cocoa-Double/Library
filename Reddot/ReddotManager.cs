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
    /// 서버 동기화처럼 한 번에 많은 레드닷을 바꿀 때는 <c>using (ReddotManager.BeginBatch()) { ... }</c> 로 묶으세요.
    /// 묶음 안에서는 개수만 바뀌고, 묶음이 끝날 때 합계가 실제로 바뀐 레드닷마다 알림이 한 번씩만 갑니다(햄버거 같은 상위 레드닷이 변경 수만큼 다시 그려지지 않습니다).
    /// </para>
    /// <para>
    /// 레드닷 목록은 Resources/ReddotRegistry 에 두면 처음 쓰일 때 자동으로 읽고, 다른 곳에 두면 Initialize 로 넘기세요. 코드로 관계를 더하려면 Link 를 씁니다.
    /// 목록에 없는 키를 쓰면 에디터와 개발 빌드에서 키마다 한 번 경고합니다. 메인 스레드에서만 다루세요(다른 스레드에서 쓰면 거부하고 오류를 남깁니다).
    /// </para>
    /// </remarks>
    public static partial class ReddotManager
    {
        #region Constants

        /// <summary>
        /// 키와 ID 를 잇는 기호. 예: NewItem#22. 목록의 키에는 쓰지 마세요. ID 는 한 단계만 붙습니다(NewItem#22#3 의 부모는 NewItem 입니다).
        /// </summary>
        public const char IdSeparator = '#';

        //== 풀에 남겨 둘 목록 수의 상한. 넘치는 것은 버려 GC 에 맡깁니다.
        private const int MaxPooledListCount = 16;

        #endregion

        #region Static Fields

        private static readonly Dictionary<string, Node> _nodeByKey = new Dictionary<string, Node>();
        private static readonly Dictionary<string, SubscriberList> _subscribersByKey = new Dictionary<string, SubscriberList>();
        private static readonly HashSet<string> _warnedKeys = new HashSet<string>();
        private static readonly List<KeyValuePair<string, string>> _codeLinks = new List<KeyValuePair<string, string>>();
        private static Action<string, int> _changed;

        //== _changed 의 호출 목록 캐시. 구독이 바뀔 때만 다시 만들어 알림마다 배열을 할당하지 않습니다.
        private static Delegate[] _changedInvocationList;

        private static ReddotRegistry _registry;
        private static bool _isInitialized;
        private static int _stateGeneration;
        private static int _mainThreadId;

        //== 진행 중인 알림의 중첩 깊이. 0 이 아니면 구독자 목록에서 항목을 빼지 않고 null 로 비워 둡니다.
        private static int _notifyDepth;
        private static readonly List<SubscriberList> _pendingCompactLists = new List<SubscriberList>();

        //== 열려 있는 묶음의 토큰. 같은 범위를 두 번 Dispose 해도 한 번만 닫히게 토큰으로 구분합니다.
        private static readonly List<int> _openBatches = new List<int>();
        private static int _batchTokenCounter;

        //== 묶음 동안 알림을 미뤄 둔 레드닷. 보낼 때는 예비 목록과 바꿔 끼워, 알림 도중 새 묶음이 열려도 순회 중인 목록이 바뀌지 않게 합니다.
        private static List<Node> _dirtyNodes = new List<Node>();
        private static List<Node> _spareDirtyNodes;

        //== 작업용 목록과 구독자 목록 풀. 알림 도중 같은 작업이 다시 불려도 서로 다른 목록을 쓰도록 빌려 쓰고 돌려줍니다.
        private static readonly Stack<List<Node>> _nodeListPool = new Stack<List<Node>>();
        private static readonly Stack<SubscriberList> _subscriberListPool = new Stack<SubscriberList>();

        //== 조상 계산용 스택. 조상 계산은 알림을 부르지 않아 끼어들 일이 없으므로 하나를 재사용합니다.
        private static readonly Stack<Node> _ancestorStack = new Stack<Node>();
        private static int _stamp;

        //== 관계 버전. 관계가 바뀔 때마다 올려 모든 조상 목록 캐시를 한 번에(O(1)) 무효로 만듭니다.
        private static int _topologyVersion;

        //== Key 가 문자열을 만들 때 쓰는 버퍼. 읽기 API 는 스레드를 검사하지 않으므로 스레드마다 따로 둡니다.
        [ThreadStatic] private static char[] _keyBuffer;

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

        /// <summary>BeginBatch 로 연 묶음이 하나라도 열려 있는지.</summary>
        public static bool IsBatching
        {
            get { return _openBatches.Count > 0; }
        }

        #endregion

        #region Events

        /// <summary>어느 레드닷이든 합계가 바뀌면 키와 새 합계로 발생합니다. 디버거 창이 씁니다.</summary>
        public static event Action<string, int> Changed
        {
            add
            {
                _changed += value;
                _changedInvocationList = null;
            }
            remove
            {
                _changed -= value;
                _changedInvocationList = null;
            }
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
                    AddEdge(nodes[i], GetOrCreate(nodes[i].Key.Substring(0, separator), false, null));
                }
            }

            for (int i = 0; i < _codeLinks.Count; i++)
            {
                LinkCore(GetOrCreate(_codeLinks[i].Key, false, null), _codeLinks[i].Value);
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

                    Node node = GetOrCreate(entry.key, false, null);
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

            Node node = GetOrCreate(child, false, null);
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

            //== 정수는 박싱된 채로 들어와도 할당이 적은 숫자 경로로 보냅니다. 결과 문자열은 같습니다.
            if (id is int intId)
            {
                return Key(key, (long)intId);
            }

            if (id is long longId)
            {
                return Key(key, longId);
            }

            string text = id is IFormattable formattable && !(id is Enum) ? formattable.ToString(null, CultureInfo.InvariantCulture) : id.ToString();
            return key + IdSeparator + text;
        }

        /// <summary>정수 ID 로 키를 만듭니다. Key(key, (object)id) 와 같은 키지만 박싱 없이 문자열 하나만 만듭니다.</summary>
        /// <remarks>
        /// int 도 이 오버로드(와 다른 long 오버로드)로 옵니다. char 는 숫자로 바뀌어 문자 코드로 붙습니다('c' → 99). 글자로 붙이려면 string 이나 object 로 넘기세요.
        /// default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.
        /// </remarks>
        public static string Key(string key, long id)
        {
            string baseKey = key ?? string.Empty;
            bool isNegative = id < 0L;

            //== long.MinValue 는 부호를 바꾸면 넘치므로 하나 더한 뒤 부호를 바꾸고 다시 하나를 더합니다.
            ulong magnitude = isNegative ? (ulong)(-(id + 1L)) + 1UL : (ulong)id;

            int digitCount = 1;
            for (ulong value = magnitude; value >= 10UL; value /= 10UL)
            {
                digitCount++;
            }

            int length = baseKey.Length + 1 + (isNegative ? 1 : 0) + digitCount;
            char[] buffer = _keyBuffer;
            if (buffer == null || buffer.Length < length)
            {
                buffer = new char[Math.Max(length, 64)];
                _keyBuffer = buffer;
            }

            baseKey.CopyTo(0, buffer, 0, baseKey.Length);
            int position = baseKey.Length;
            buffer[position++] = IdSeparator;

            //== InvariantCulture 의 음수 기호와 같습니다.
            if (isNegative)
            {
                buffer[position++] = '-';
            }

            ulong remaining = magnitude;
            for (int i = length - 1; i >= position; i--)
            {
                buffer[i] = (char)('0' + (int)(remaining % 10UL));
                remaining /= 10UL;
            }

            return new string(buffer, 0, length);
        }

        #endregion

        #region Public API - Batch

        /// <summary>
        /// 여러 레드닷을 한꺼번에 바꿀 때 알림을 묶습니다. 돌려받은 값을 Dispose 하면(using) 묶음이 끝나고,
        /// 합계가 실제로 바뀐 레드닷마다 구독자에게 한 번씩만 알립니다. 묶음은 겹쳐 열 수 있고, 가장 바깥 묶음이 끝날 때 보냅니다.
        /// </summary>
        /// <remarks>
        /// 묶음 안에서도 GetCount 는 바로 바뀐 값을 돌려줍니다. 미뤄지는 것은 구독자 알림과 Changed 이벤트뿐입니다.
        /// 메인 스레드가 아니면 거부하고 아무 일도 하지 않는 값을 돌려줍니다.
        /// </remarks>
        public static BatchScope BeginBatch()
        {
            if (!BeginWrite())
            {
                return default;
            }

            //== 0 은 default 값이 쓰는 토큰이라 건너뜁니다.
            int token = unchecked(++_batchTokenCounter);
            if (token == 0)
            {
                token = unchecked(++_batchTokenCounter);
            }

            _openBatches.Add(token);
            return new BatchScope(token);
        }

        #endregion

        #region Public API - Write

        /// <summary>
        /// 레드닷을 켭니다. 꺼져 있으면 자기 개수가 1 이 되고, 이미 켜져 있으면 쌓인 개수를 그대로 둡니다. 여러 번 불러도 같습니다.
        /// 서버가 준 개수를 맞출 때는 SetCount, 하나씩 도착할 때는 Add 를 쓰세요.
        /// </summary>
        public static void On(string key)
        {
            OnCore(key, null);
        }

        /// <summary>ID 가 붙은 레드닷을 켭니다. 예: On("NewItem", 22)</summary>
        public static void On(string key, object id)
        {
            On(Key(key, id));
        }

        /// <summary>정수 ID 가 붙은 레드닷을 켭니다. 박싱하지 않습니다. char 는 문자 코드로 붙습니다(Key(string, long) 참고).</summary>
        public static void On(string key, long id)
        {
            OnCore(Key(key, id), GetBaseKeyHint(key));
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

        /// <summary>정수 ID 가 붙은 레드닷을 끕니다. 박싱하지 않습니다.</summary>
        public static void Off(string key, long id)
        {
            SetCountCore(Key(key, id), GetBaseKeyHint(key), 0);
        }

        /// <summary>자기 개수를 정합니다. 서버가 준 개수를 그대로 맞출 때 씁니다. 0 보다 작으면 0 으로 봅니다.</summary>
        public static void SetCount(string key, int count)
        {
            SetCountCore(key, null, count);
        }

        /// <summary>정수 ID 가 붙은 레드닷의 자기 개수를 정합니다.</summary>
        public static void SetCount(string key, long id, int count)
        {
            SetCountCore(Key(key, id), GetBaseKeyHint(key), count);
        }

        /// <summary>자기 개수에 더합니다. 우편이 한 통씩 도착할 때처럼 씁니다.</summary>
        public static void Add(string key, int amount = 1)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true, null);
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

            List<Node> targets = RentNodeList();
            try
            {
                CollectDescendants(node, NextStamp(), targets);
                ClearNodes(targets);
            }
            finally
            {
                ReturnNodeList(targets);
            }
        }

        /// <summary>모든 레드닷의 개수를 0 으로 만듭니다. 계정을 바꿀 때 씁니다. 관계와 구독은 남깁니다.</summary>
        public static void ClearAll()
        {
            if (!BeginWrite())
            {
                return;
            }

            List<Node> targets = RentNodeList();
            try
            {
                foreach (Node node in _nodeByKey.Values)
                {
                    targets.Add(node);
                }

                ClearNodes(targets);
            }
            finally
            {
                ReturnNodeList(targets);
            }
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

        /// <summary>정수 ID 가 붙은 레드닷의 개수 합. 박싱하지 않습니다.</summary>
        public static int GetCount(string key, long id)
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

        /// <summary>정수 ID 가 붙은 레드닷이 켜져 있는지. 박싱하지 않습니다.</summary>
        public static bool IsOn(string key, long id)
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
            GetOrCreate(key, true, null);

            Subscription subscription = new Subscription(key, handler, _stateGeneration);
            if (!_subscribersByKey.TryGetValue(key, out SubscriberList subscribers))
            {
                subscribers = _subscriberListPool.Count > 0 ? _subscriberListPool.Pop() : new SubscriberList();
                _subscribersByKey.Add(key, subscribers);
            }

            //== 알림 도중 더해진 구독자는 순회가 시작될 때의 개수 밖에 있으므로 이번 알림을 받지 않습니다.
            subscribers.Items.Add(subscription);
            subscribers.ActiveCount++;

            //== 묶음 중에 구독하면 지금 합계는 묶음 중간 값일 수 있습니다. invokeImmediately 와 상관없이 묶음이 끝날 때 최종 합계를 꼭 보냅니다.
            //== (예: Off → 구독해 0 표시 → On 이면 처음과 끝이 같아 알림이 없어, 표시가 0 에 머뭅니다.)
            if (IsBatching && _nodeByKey.TryGetValue(key, out Node subscribedNode))
            {
                MarkDirty(subscribedNode, subscribedNode.Count);
                subscribedNode.ForceNotify = true;
            }

            if (invokeImmediately)
            {
                InvokeSafely(subscription, key, GetCount(key));
            }

            return subscription;
        }

        #endregion

        #region Initialization

        //== 도메인 리로드를 끈 에디터에서 이전 플레이의 개수, 관계, 구독이 남지 않게 합니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _nodeByKey.Clear();
            _subscribersByKey.Clear();
            _warnedKeys.Clear();
            _codeLinks.Clear();
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _changed = null;
            _changedInvocationList = null;
            _registry = null;
            _isInitialized = false;
            _stateGeneration++;
            _notifyDepth = 0;
            _pendingCompactLists.Clear();
            _openBatches.Clear();
            _dirtyNodes.Clear();
            _spareDirtyNodes = null;
            _nodeListPool.Clear();
            _subscriberListPool.Clear();
            _ancestorStack.Clear();
        }

        #endregion
    }
}
