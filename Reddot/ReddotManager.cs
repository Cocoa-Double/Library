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

            //== 묶음 처리 중 알림을 미뤄 둔 레드닷인지와, 처음 미룰 때의 합계. 묶음이 끝날 때 합계가 그대로면 알리지 않습니다.
            public bool IsDirty;
            public int DirtyStartCount;

            //== 묶음 도중 구독자가 붙은 레드닷. 그 구독자는 묶음 중간 값을 받았을 수 있으므로, 처음과 끝 합계가 같아도 묶음이 끝날 때 알립니다.
            public bool ForceNotify;

            //== Recalculate 와 ClearNodes 가 바뀌기 전 합계를 잠시 적어 두는 칸. 레드닷 수만큼의 딕셔너리를 만들지 않기 위해서입니다.
            public int PrevCount;

            //== 순회 표시와 변경 표시. 작업마다 새 번호를 써서, 같은 작업에서 두 번 방문하거나 두 번 기록하지 않습니다. HashSet 할당을 피합니다.
            //== 조상 계산이 변경 기록 도중에 끼어들 수 있어 두 칸을 나눠 둡니다.
            public int VisitStamp;
            public int TouchStamp;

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
            }

            public bool IsActive
            {
                get { return _key != null; }
            }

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
                    Unsubscribe(key, this);
                }
            }

            public void Invoke(int count)
            {
                if (_key != null)
                {
                    _handler(count);
                }
            }
        }

        //== 키 하나의 구독자 목록. 알림 도중에는 풀린 자리를 null 로 비워 두기만 하고, 알림이 모두 끝난 뒤 한꺼번에 당깁니다.
        //== 그래야 알림이 인덱스로 순회하는 동안 순서가 밀려 남은 구독자를 건너뛰지 않습니다.
        private sealed class SubscriberList
        {
            public readonly List<Subscription> Items = new List<Subscription>();

            //== 아직 풀리지 않은 구독자 수. Items 에는 알림 도중 풀린 null 자리가 섞여 있을 수 있습니다.
            public int ActiveCount;

            //== 당길 목록에 이미 올라 있는지 여부.
            public bool NeedsCompact;
        }

        /// <summary>
        /// BeginBatch 가 돌려주는 묶음 범위. using 으로 감싸면 끝날 때 미뤄 둔 알림을 한 번에 보냅니다.
        /// 여러 번 Dispose 해도 한 번만 처리되고, default 값은 아무 일도 하지 않습니다.
        /// </summary>
        public readonly struct BatchScope : IDisposable
        {
            private readonly int _token;

            internal BatchScope(int token)
            {
                _token = token;
            }

            /// <summary>묶음을 끝냅니다. 가장 바깥 묶음이 끝나면 바뀐 레드닷마다 알림을 한 번씩 보냅니다.</summary>
            public void Dispose()
            {
                EndBatch(_token);
            }
        }

        #endregion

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
        /// <remarks>char 는 int 로 바뀌어 문자 코드 숫자로 붙습니다('c' → 99). 예전처럼 글자로 붙이려면 string 이나 object 로 넘기세요. default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.</remarks>
        public static string Key(string key, int id)
        {
            return Key(key, (long)id);
        }

        /// <summary>정수 ID 로 키를 만듭니다. Key(key, (object)id) 와 같은 키지만 박싱 없이 문자열 하나만 만듭니다.</summary>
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

        /// <summary>정수 ID 가 붙은 레드닷을 켭니다. 박싱하지 않습니다.</summary>
        /// <remarks>char 는 int 로 바뀌어 문자 코드 숫자로 붙습니다('c' → 99). 예전처럼 글자로 붙이려면 string 이나 object 로 넘기세요. default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.</remarks>
        public static void On(string key, int id)
        {
            On(key, (long)id);
        }

        /// <summary>정수 ID 가 붙은 레드닷을 켭니다. 박싱하지 않습니다.</summary>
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
        /// <remarks>char 는 int 로 바뀌어 문자 코드 숫자로 붙습니다('c' → 99). 예전처럼 글자로 붙이려면 string 이나 object 로 넘기세요. default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.</remarks>
        public static void Off(string key, int id)
        {
            Off(key, (long)id);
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

        /// <summary>정수 ID 가 붙은 레드닷의 자기 개수를 정합니다. 예: SetCount("Mail", 7, 3) → Mail#7 = 3</summary>
        /// <remarks>char 는 int 로 바뀌어 문자 코드 숫자로 붙습니다('c' → 99). 예전처럼 글자로 붙이려면 string 이나 object 로 넘기세요. default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.</remarks>
        public static void SetCount(string key, int id, int count)
        {
            SetCount(key, (long)id, count);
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
        /// <remarks>char 는 int 로 바뀌어 문자 코드 숫자로 붙습니다('c' → 99). 예전처럼 글자로 붙이려면 string 이나 object 로 넘기세요. default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.</remarks>
        public static int GetCount(string key, int id)
        {
            return GetCount(Key(key, (long)id));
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
        /// <remarks>char 는 int 로 바뀌어 문자 코드 숫자로 붙습니다('c' → 99). 예전처럼 글자로 붙이려면 string 이나 object 로 넘기세요. default 리터럴도 이 오버로드로 와서 "#0" 이 붙습니다.</remarks>
        public static bool IsOn(string key, int id)
        {
            return GetCount(Key(key, (long)id)) > 0;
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
            if (!IsMainThread())
            {
                Log.Error("[ReddotManager] 메인 스레드가 아닌 곳에서 불렸습니다. 서버 콜백이라면 메인 스레드로 넘긴 뒤 부르세요(UniTask.SwitchToMainThread 등).", LogColor.Red);
                return false;
            }

            EnsureInitialized();
            return true;
        }

        private static bool IsMainThread()
        {
            return _mainThreadId == 0 || Thread.CurrentThread.ManagedThreadId == _mainThreadId;
        }

        //== 정수 ID 경로에서 기본 키를 그대로 넘겨, 새 ID 레드닷을 만들 때 Substring 으로 다시 잘라내지 않게 합니다.
        //== 키에 이미 구분 기호가 있으면 기본 키가 첫 구분 기호 앞부분이라 넘기지 않습니다.
        private static string GetBaseKeyHint(string key)
        {
            return !string.IsNullOrEmpty(key) && key.IndexOf(IdSeparator) < 0 ? key : null;
        }

        //== baseKeyHint 는 key 의 첫 구분 기호 앞부분과 같을 때만 넘깁니다. null 이면 key 에서 잘라냅니다.
        private static Node GetOrCreate(string key, bool warnIfUnknown, string baseKeyHint)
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
                Node baseNode = GetOrCreate(baseKeyHint ?? key.Substring(0, separator), warnIfUnknown, null);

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

            Node parent = GetOrCreate(parentKey, false, null);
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

        //== 작업마다 새 표시 번호를 냅니다. 0 은 아직 표시된 적 없는 레드닷의 값이라 건너뜁니다.
        private static int NextStamp()
        {
            unchecked
            {
                _stamp++;
                if (_stamp == 0)
                {
                    _stamp = 1;
                }
            }

            return _stamp;
        }

        //== root 자신을 포함해 아래에 target 이 있는지. 찾는 즉시 멈춥니다.
        private static bool IsDescendant(Node root, Node target)
        {
            return ContainsDescendant(root, target, NextStamp());
        }

        private static bool ContainsDescendant(Node node, Node target, int stamp)
        {
            if (node.VisitStamp == stamp)
            {
                return false;
            }

            node.VisitStamp = stamp;
            if (node == target)
            {
                return true;
            }

            for (int i = 0; i < node.Children.Count; i++)
            {
                if (ContainsDescendant(node.Children[i], target, stamp))
                {
                    return true;
                }
            }

            return false;
        }

        private static void CollectDescendants(Node node, int stamp, List<Node> result)
        {
            if (node.VisitStamp == stamp)
            {
                return;
            }

            node.VisitStamp = stamp;
            result.Add(node);
            for (int i = 0; i < node.Children.Count; i++)
            {
                CollectDescendants(node.Children[i], stamp, result);
            }
        }

        private static List<Node> GetAncestors(Node node)
        {
            if (node.Ancestors != null)
            {
                return node.Ancestors;
            }

            List<Node> ancestors;
            if (node.Parents.Count == 1)
            {
                //== 부모가 하나면 조상은 부모와 부모의 조상입니다. 순환이 없어 부모의 조상에는 부모 자신이 없고, 깊이 우선으로 모은 순서도 같습니다.
                //== ID 레드닷이 대부분 이 경우라, 새 ID 레드닷마다 HashSet 과 Stack 을 만들지 않고 목록 하나만 만듭니다.
                Node parent = node.Parents[0];
                List<Node> parentAncestors = GetAncestors(parent);
                ancestors = new List<Node>(parentAncestors.Count + 1);
                ancestors.Add(parent);
                ancestors.AddRange(parentAncestors);
            }
            else
            {
                ancestors = new List<Node>();
                int stamp = NextStamp();
                Stack<Node> stack = _ancestorStack;
                stack.Clear();
                for (int i = 0; i < node.Parents.Count; i++)
                {
                    stack.Push(node.Parents[i]);
                }

                while (stack.Count > 0)
                {
                    Node current = stack.Pop();
                    if (current.VisitStamp == stamp)
                    {
                        continue;
                    }

                    current.VisitStamp = stamp;
                    ancestors.Add(current);
                    for (int i = 0; i < current.Parents.Count; i++)
                    {
                        stack.Push(current.Parents[i]);
                    }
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
            List<Node> changed = RentNodeList();
            try
            {
                foreach (Node node in _nodeByKey.Values)
                {
                    node.PrevCount = node.Count;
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

                //== 알림 중 구독자가 레드닷을 만들면 딕셔너리가 바뀌므로, 바뀐 것을 먼저 모은 뒤 알립니다.
                foreach (Node node in _nodeByKey.Values)
                {
                    if (node.Count != node.PrevCount)
                    {
                        changed.Add(node);
                    }
                }

                NotifyChanged(changed);
            }
            finally
            {
                ReturnNodeList(changed);
            }
        }

        #endregion

        #region Private Helpers - Count

        private static void OnCore(string key, string baseKeyHint)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true, baseKeyHint);
            if (node != null)
            {
                ApplySelfCount(node, Math.Max(node.SelfCount, 1));
            }
        }

        private static void SetCountCore(string key, string baseKeyHint, int count)
        {
            if (!BeginWrite())
            {
                return;
            }

            Node node = GetOrCreate(key, true, baseKeyHint);
            if (node == null)
            {
                return;
            }

            WarnIfOnlyChildren(node, count);
            ApplySelfCount(node, Math.Max(0, count));
        }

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

            //== 묶음 중이면 구독자를 부르지 않고 표시만 해 둡니다. 구독자가 불리지 않으므로 이전 합계(지금 합계 - delta)가 그대로 맞습니다.
            if (IsBatching)
            {
                MarkDirty(node, node.Count - delta);
                for (int i = 0; i < ancestors.Count; i++)
                {
                    MarkDirty(ancestors[i], ancestors[i].Count - delta);
                }
            }
            else
            {
                Notify(node);
                for (int i = 0; i < ancestors.Count; i++)
                {
                    Notify(ancestors[i]);
                }
            }

            TryRelease(node);
        }

        //== 자기 개수를 한꺼번에 0 으로 만들고, 각 레드닷의 자기 개수를 그 조상들에서만 빼 합계를 맞춥니다.
        //== 전체를 다시 세지 않으므로 지울 레드닷과 그 조상만큼만 일합니다. 바뀐 레드닷마다 알림은 한 번만 갑니다.
        private static void ClearNodes(List<Node> targets)
        {
            List<Node> touched = RentNodeList();
            try
            {
                //== 이 단계는 구독자를 부르지 않으므로 끼어드는 변경 없이 이전 합계를 정확히 적어 둡니다.
                int stamp = NextStamp();
                for (int i = 0; i < targets.Count; i++)
                {
                    Node target = targets[i];
                    int selfCount = target.SelfCount;
                    if (selfCount == 0)
                    {
                        continue;
                    }

                    target.SelfCount = 0;
                    Touch(target, stamp, touched);
                    target.Count -= selfCount;

                    List<Node> ancestors = GetAncestors(target);
                    for (int a = 0; a < ancestors.Count; a++)
                    {
                        Touch(ancestors[a], stamp, touched);
                        ancestors[a].Count -= selfCount;
                    }
                }

                if (touched.Count == 0)
                {
                    return;
                }

                //== 더하고 빼서 제자리로 돌아온 레드닷은 알리지 않습니다. 알림 전에 걸러 두어야 알림 도중의 변경에 판단이 흔들리지 않습니다.
                int write = 0;
                for (int i = 0; i < touched.Count; i++)
                {
                    if (touched[i].Count != touched[i].PrevCount)
                    {
                        touched[write++] = touched[i];
                    }
                }

                touched.RemoveRange(write, touched.Count - write);
                NotifyChanged(touched);

                for (int i = 0; i < targets.Count; i++)
                {
                    TryRelease(targets[i]);
                }
            }
            finally
            {
                ReturnNodeList(touched);
            }
        }

        private static void Touch(Node node, int stamp, List<Node> touched)
        {
            if (node.TouchStamp == stamp)
            {
                return;
            }

            node.TouchStamp = stamp;
            node.PrevCount = node.Count;
            touched.Add(node);
        }

        //== 합계가 바뀐 레드닷들을 알립니다. 묶음 중이면 표시만 해 둡니다. 호출 전 각 레드닷의 PrevCount 에 이전 합계가 있어야 합니다.
        private static void NotifyChanged(List<Node> changed)
        {
            if (IsBatching)
            {
                for (int i = 0; i < changed.Count; i++)
                {
                    MarkDirty(changed[i], changed[i].PrevCount);
                }

                return;
            }

            for (int i = 0; i < changed.Count; i++)
            {
                Notify(changed[i]);
            }
        }

        //== 꺼져 있고 보는 컴포넌트도 없는 ID 레드닷은 지웁니다. 스크롤로 지나간 아이템 ID 가 계속 쌓이지 않게 합니다.
        private static void TryRelease(Node node)
        {
            if (node.SelfCount != 0 || node.Children.Count != 0 || node.Key.IndexOf(IdSeparator) <= 0 || _subscribersByKey.ContainsKey(node.Key))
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

        private static List<Node> RentNodeList()
        {
            return _nodeListPool.Count > 0 ? _nodeListPool.Pop() : new List<Node>();
        }

        private static void ReturnNodeList(List<Node> list)
        {
            list.Clear();
            if (_nodeListPool.Count < MaxPooledListCount)
            {
                _nodeListPool.Push(list);
            }
        }

        #endregion

        #region Private Helpers - Batch

        private static void MarkDirty(Node node, int previousCount)
        {
            if (node.IsDirty)
            {
                return;
            }

            node.IsDirty = true;
            node.DirtyStartCount = previousCount;
            _dirtyNodes.Add(node);
        }

        private static void EndBatch(int token)
        {
            if (token == 0)
            {
                return;
            }

            if (!IsMainThread())
            {
                Log.Error("[ReddotManager] 메인 스레드가 아닌 곳에서 묶음을 닫으려 했습니다. 묶음은 연 스레드(메인 스레드)에서 닫으세요.", LogColor.Red);
                return;
            }

            //== 이미 닫힌 범위를 다시 Dispose 했거나, 도메인 리로드를 끈 에디터에서 이전 플레이의 범위가 닫히는 경우는 무시합니다.
            int index = _openBatches.LastIndexOf(token);
            if (index < 0)
            {
                return;
            }

            //== 이 범위 뒤에 열린 범위가 아직 남아 있으면 Dispose 를 빠뜨린 것입니다. 남겨 두면 알림이 영영 나가지 않으므로 함께 닫습니다.
            int leakedCount = _openBatches.Count - index - 1;
            if (leakedCount > 0)
            {
                Log.Warning($"[ReddotManager] 닫히지 않은 안쪽 묶음 {leakedCount} 개를 바깥 묶음과 함께 닫습니다. BeginBatch 는 using 으로 감싸세요.", LogColor.Yellow);
            }

            _openBatches.RemoveRange(index, _openBatches.Count - index);
            if (_openBatches.Count == 0)
            {
                FlushDirty();
            }
        }

        private static void FlushDirty()
        {
            if (_dirtyNodes.Count == 0)
            {
                return;
            }

            //== 알림 도중 구독자가 새 묶음을 열고 닫으면 다시 이곳으로 들어오므로, 순회할 목록을 먼저 떼어 냅니다.
            List<Node> nodes = _dirtyNodes;
            _dirtyNodes = _spareDirtyNodes ?? new List<Node>();
            _spareDirtyNodes = null;

            try
            {
                //== 표시를 먼저 모두 지워 두어야, 알림 도중의 변경이 다시 표시되거나 바로 알려집니다.
                for (int i = 0; i < nodes.Count; i++)
                {
                    nodes[i].IsDirty = false;
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    Node node = nodes[i];
                    bool isForced = node.ForceNotify;
                    node.ForceNotify = false;
                    if (!isForced && node.Count == node.DirtyStartCount)
                    {
                        continue;
                    }

                    if (_nodeByKey.TryGetValue(node.Key, out Node current))
                    {
                        //== 지워졌다가 같은 키로 다시 만들어진 레드닷이면 옛 값을 보내지 않습니다. 새 레드닷은 바뀌었다면 따로 표시되어 있습니다.
                        if (current == node)
                        {
                            Notify(node);
                        }

                        continue;
                    }

                    //== 묶음 도중 꺼져서 지워진 ID 레드닷. 구독자는 없지만 디버거가 꺼진 값을 볼 수 있게 Changed 만 보냅니다.
                    RaiseChanged(node);
                }
            }
            finally
            {
                nodes.Clear();
                if (_spareDirtyNodes == null)
                {
                    _spareDirtyNodes = nodes;
                }
            }
        }

        #endregion

        #region Private Helpers - Notify

        private static void Notify(Node node)
        {
            //== 알림 도중 지워졌다가 같은 키로 다시 만들어진 레드닷이면, 옛 값을 새 구독자에게 보내지 않습니다.
            if (!_nodeByKey.TryGetValue(node.Key, out Node current) || current != node)
            {
                return;
            }

            if (_subscribersByKey.TryGetValue(node.Key, out SubscriberList subscribers))
            {
                _notifyDepth++;
                try
                {
                    //== 알림 도중에는 목록이 줄지 않고(풀린 자리는 null) 뒤에만 붙으므로, 시작할 때의 개수까지만 인덱스로 돌면 그때의 구독자를 빠짐없이 한 번씩 부릅니다.
                    List<Subscription> items = subscribers.Items;
                    int count = items.Count;
                    for (int i = 0; i < count; i++)
                    {
                        Subscription subscription = items[i];
                        if (subscription != null && subscription.IsActive)
                        {
                            InvokeSafely(subscription, node.Key, node.Count);
                        }
                    }
                }
                finally
                {
                    _notifyDepth--;
                    if (_notifyDepth == 0)
                    {
                        CompactPendingLists();
                    }
                }
            }

            RaiseChanged(node);
        }

        private static void RaiseChanged(Node node)
        {
            Action<string, int> changed = _changed;
            if (changed == null)
            {
                return;
            }

            //== 캐시한 배열은 고치지 않고 구독이 바뀌면 새로 만드므로, 순회 도중 구독이 바뀌어도 이번 순회는 지금 배열로 끝납니다.
            Delegate[] changedList = _changedInvocationList;
            if (changedList == null)
            {
                changedList = changed.GetInvocationList();
                _changedInvocationList = changedList;
            }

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

        private static void InvokeSafely(Subscription subscription, string key, int count)
        {
            try
            {
                subscription.Invoke(count);
            }
            catch (Exception exception)
            {
                Log.Error($"[ReddotManager] '{key}' 구독자에서 예외 발생: {exception}", LogColor.Red);
            }
        }

        private static void Unsubscribe(string key, Subscription subscription)
        {
            if (!_subscribersByKey.TryGetValue(key, out SubscriberList subscribers))
            {
                return;
            }

            int index = subscribers.Items.IndexOf(subscription);
            if (index < 0)
            {
                return;
            }

            //== 알림 도중이면 자리를 비워 두기만 합니다. 빼면 순회 중인 인덱스가 밀려 남은 구독자를 건너뜁니다.
            if (_notifyDepth > 0)
            {
                subscribers.Items[index] = null;
                if (!subscribers.NeedsCompact)
                {
                    subscribers.NeedsCompact = true;
                    _pendingCompactLists.Add(subscribers);
                }
            }
            else
            {
                subscribers.Items.RemoveAt(index);
            }

            subscribers.ActiveCount--;
            if (subscribers.ActiveCount > 0)
            {
                return;
            }

            //== 순회 중인 알림은 목록 자체를 붙잡고 있으므로 딕셔너리에서는 바로 빼도 됩니다. 같은 키로 다시 구독하면 새 목록을 씁니다.
            _subscribersByKey.Remove(key);

            //== 알림 도중에는 아직 순회 중일 수 있어 풀에 돌려주지 않습니다.
            if (_notifyDepth == 0 && _subscriberListPool.Count < MaxPooledListCount)
            {
                subscribers.Items.Clear();
                _subscriberListPool.Push(subscribers);
            }

            if (_nodeByKey.TryGetValue(key, out Node node))
            {
                TryRelease(node);
            }
        }

        //== 알림 도중 비워 둔 자리를 당깁니다. 모든 알림이 끝난 뒤(깊이 0)에만 부릅니다.
        private static void CompactPendingLists()
        {
            for (int i = 0; i < _pendingCompactLists.Count; i++)
            {
                SubscriberList subscribers = _pendingCompactLists[i];
                subscribers.NeedsCompact = false;

                List<Subscription> items = subscribers.Items;
                int write = 0;
                for (int read = 0; read < items.Count; read++)
                {
                    if (items[read] != null)
                    {
                        items[write++] = items[read];
                    }
                }

                items.RemoveRange(write, items.Count - write);
            }

            _pendingCompactLists.Clear();
        }

        #endregion

        #region Private Helpers - Warnings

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
