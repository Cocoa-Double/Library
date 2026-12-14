using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 알림 영역(트레이) 아이콘과 오른쪽 클릭 메뉴.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 아이콘과 메뉴는 전용 백그라운드 스레드의 메시지 루프가 띄웁니다. 유니티 메인 스레드가 바쁘거나 창이 클릭 통과 중이어도 메뉴가 바로 뜨게 하기 위해서입니다.
    /// 항목을 누르면 그 처리(onClick)는 다음 프레임 메인 스레드에서 실행되므로 그 안에서 유니티 API 를 써도 됩니다.
    /// </para>
    /// <para>
    /// 표시와 숨김은 DesktopWindow 가 인스펙터 설정에 따라 정합니다. 클릭을 메인 스레드에서 처리하는 일은 DesktopTray 가 직접 만든 숨은 컴포넌트(DesktopTrayPump, 씬을 넘어 유지)가 매 프레임 하므로
    /// DesktopWindow 가 꺼져 있어도 메뉴가 동작합니다. 실제 아이콘은 DesktopWindow 가 시작한 메시지 스레드가 띄웁니다.
    /// 메뉴는 직접 더한 항목, 구분선, 내장 항목(항상 위, 작업 표시줄에 표시, 클릭 통과, 불투명도, 위치 초기화, Windows 시작 시 실행, 종료) 순서로 보입니다.
    /// </para>
    /// <para>
    /// Windows 플레이어에서만 실제 아이콘이 생깁니다. 에디터에서는 IsSupported 가 false 이고, DesktopWindow 인스펙터에서 메뉴 항목을 눌러 보는 모의 기능을 씁니다.
    /// </para>
    /// </remarks>
    public static class DesktopTray
    {
        #region Constants

        //== 체크·활성 함수를 다시 평가하는 간격. 메뉴는 사람이 여는 것이라 이 정도 지연은 보이지 않습니다.
        private const float StateRefreshInterval = 0.25f;

        #endregion

        #region Static Fields

        private static readonly List<DesktopTrayItem> CustomItems = new List<DesktopTrayItem>();
        private static readonly List<DesktopTrayItem> BuiltInItems = new List<DesktopTrayItem>();
        private static readonly Dictionary<int, DesktopTrayItem> ItemById = new Dictionary<int, DesktopTrayItem>();

        //== 직전 사본을 만들 때의 체크·활성 상태. 상태가 그대로면 사본을 새로 만들지 않아 평소에는 할당이 없습니다.
        private static readonly List<int> LastStates = new List<int>();
        private static readonly List<int> ScratchStates = new List<int>();

        //== 트레이 스레드가 넣고 메인 스레드가 꺼냅니다. lock 으로만 다룹니다.
        private static readonly object CommandLock = new object();
        private static readonly List<int> PendingCommands = new List<int>();
        private static readonly List<int> DrainBuffer = new List<int>();
        private static int _pendingLeftClicks;

        //== 트레이 스레드가 아이콘 등록을 끝내 실패하면 1, 다시 성공하면 0 을 씁니다. 메인 스레드는 바뀐 순간에만 알립니다.
        private static int _iconFailedFlag;
        private static bool _iconFailedNotified;

        private static int _nextId;
        private static bool _isStructureDirty = true;
        private static float _nextStateRefresh;
        private static DesktopTrayMenuSnapshot _snapshot = DesktopTrayMenuSnapshot.Empty;
        private static bool _isVisible;
        private static string _tooltip = string.Empty;
        private static string _iconPath = string.Empty;
        private static DesktopTrayPump _pump;

        #endregion

        #region Events

        /// <summary>아이콘을 왼쪽 클릭했을 때 메인 스레드에서 발생합니다. DesktopWindow 는 기본으로 창을 앞으로 가져옵니다.</summary>
        public static event Action LeftClicked;

        //== 아이콘 등록이 끝내 실패했거나(true) 나중에 성공했을 때(false) 메인 스레드에서 발생합니다. DesktopWindow 가 작업 표시줄 숨김을 풀 때 씁니다.
        internal static event Action<bool> IconFailedChanged;

        #endregion

        #region Properties

        /// <summary>이 플랫폼에서 실제 트레이 아이콘을 띄울 수 있는지. Windows 플레이어에서만 true 입니다.</summary>
        public static bool IsSupported
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>아이콘 등록이 재시도 끝에 실패한 상태인지. 이때는 작업 표시줄 숨김이 풀립니다.</summary>
        public static bool IsIconFailed
        {
            get { return Volatile.Read(ref _iconFailedFlag) != 0; }
        }

        /// <summary>아이콘을 띄우도록 요청된 상태인지. 지원하지 않는 플랫폼에서도 요청 상태는 기록됩니다.</summary>
        public static bool IsVisible
        {
            get { return _isVisible; }
        }

        /// <summary>마우스를 올렸을 때 보이는 문구. 127 자까지 보입니다.</summary>
        public static string Tooltip
        {
            get { return _tooltip; }
        }

        /// <summary>
        /// 아이콘 파일(.ico) 경로. 비우면 실행 파일 아이콘(Player Settings 의 아이콘)을 씁니다.
        /// 상대 경로는 StreamingAssets 기준입니다.
        /// </summary>
        public static string IconPath
        {
            get { return _iconPath; }
        }

        //== 에디터 인스펙터 모의 메뉴와 트레이 스레드가 읽는 현재 사본.
        internal static DesktopTrayMenuSnapshot Snapshot
        {
            get { return Volatile.Read(ref _snapshot); }
        }

        #endregion

        #region Public Methods - Items

        /// <summary>
        /// 메뉴에 항목을 더합니다.
        /// </summary>
        /// <param name="label">표시 문구. '&amp;' 다음 글자는 단축키가 되므로 '&amp;' 자체를 보이려면 "&amp;&amp;" 로 쓰세요.</param>
        /// <param name="onClick">눌렸을 때 메인 스레드에서 실행됩니다.</param>
        /// <param name="isChecked">체크 표시 여부. null 이면 체크하지 않습니다.</param>
        /// <param name="isEnabled">누를 수 있는지. null 이면 항상 누를 수 있습니다.</param>
        public static DesktopTrayItem AddItem(string label, Action onClick, Func<bool> isChecked = null, Func<bool> isEnabled = null)
        {
            return AddRoot(CreateItem(label, onClick, isChecked, isEnabled, false, false), CustomItems);
        }

        /// <summary>구분선을 더합니다.</summary>
        public static DesktopTrayItem AddSeparator()
        {
            return AddRoot(CreateItem(null, null, null, null, true, false), CustomItems);
        }

        /// <summary>하위 메뉴를 더합니다. 돌려받은 항목의 AddItem 으로 안을 채웁니다.</summary>
        public static DesktopTrayItem AddSubmenu(string label, Func<bool> isEnabled = null)
        {
            return AddRoot(CreateItem(label, null, null, isEnabled, false, true), CustomItems);
        }

        /// <summary>직접 더한 항목을 모두 뺍니다. 내장 항목은 남습니다.</summary>
        public static void ClearItems()
        {
            for (int i = CustomItems.Count - 1; i >= 0; i--)
            {
                CustomItems[i].Remove();
            }
        }

        #endregion

        #region Public Methods - Visibility

        /// <summary>아이콘을 띄웁니다. 이미 떠 있으면 문구와 아이콘만 바꿉니다.</summary>
        public static void Show(string tooltip = null, string iconPath = null)
        {
            EnsurePump();
            _isVisible = true;
            _tooltip = string.IsNullOrEmpty(tooltip) ? Application.productName : tooltip;
            _iconPath = ResolveIconPath(iconPath);
            PushTrayState();
        }

        /// <summary>아이콘을 내립니다.</summary>
        public static void Hide()
        {
            _isVisible = false;
            PushTrayState();
        }

        #endregion

        #region Internal Methods - DesktopWindow

        //== 내장 항목을 바꿉니다. DesktopWindow 가 표시 문구 설정에 맞춰 만듭니다.
        internal static void SetBuiltInItems(List<DesktopTrayItem> items)
        {
            for (int i = 0; i < BuiltInItems.Count; i++)
            {
                BuiltInItems[i].MarkRemoved();
            }

            BuiltInItems.Clear();
            if (items != null)
            {
                BuiltInItems.AddRange(items);
            }

            MarkStructureDirty();
        }

        //== 내장 항목 목록용으로 루트에 넣지 않고 항목만 만듭니다.
        internal static DesktopTrayItem CreateDetachedItem(string label, Action onClick, Func<bool> isChecked = null, Func<bool> isEnabled = null, bool isSeparator = false, bool isSubmenu = false)
        {
            return CreateItem(label, onClick, isChecked, isEnabled, isSeparator, isSubmenu);
        }

        //== 매 프레임 메인 스레드에서 부릅니다. 트레이 스레드가 넣은 클릭을 처리하고, 메뉴 상태가 바뀌었으면 사본을 새로 넘깁니다.
        internal static void Tick(float now)
        {
            DrainCommands();

            bool iconFailed = IsIconFailed;
            if (iconFailed != _iconFailedNotified)
            {
                _iconFailedNotified = iconFailed;
                if (iconFailed)
                {
                    Log.Warning("[DesktopTray] 트레이 아이콘을 등록하지 못했습니다. 작업 표시줄 버튼을 다시 보이게 합니다.");
                }

                try
                {
                    IconFailedChanged?.Invoke(iconFailed);
                }
                catch (Exception exception)
                {
                    Log.Error($"[DesktopTray] 아이콘 상태 처리 중 예외.\n{exception}");
                }
            }

            if (_isStructureDirty || now >= _nextStateRefresh)
            {
                _nextStateRefresh = now + StateRefreshInterval;
                RefreshSnapshot(_isStructureDirty);
                _isStructureDirty = false;
            }
        }

        //== 트레이 스레드에서 부릅니다. 메인 스레드가 다음 프레임에 처리합니다.
        internal static void PostCommand(int id)
        {
            lock (CommandLock)
            {
                PendingCommands.Add(id);
            }
        }

        internal static void PostLeftClick()
        {
            Interlocked.Increment(ref _pendingLeftClicks);
        }

        //== 트레이 스레드에서 부릅니다.
        internal static void ReportIconFailed(bool failed)
        {
            Interlocked.Exchange(ref _iconFailedFlag, failed ? 1 : 0);
        }

        //== 에디터 모의 메뉴에서 누른 것처럼 처리합니다.
        internal static void SimulateCommand(int id)
        {
            PostCommand(id);
        }

        internal static void SimulateLeftClick()
        {
            PostLeftClick();
        }

        internal static DesktopTrayItem CreateItem(string label, Action onClick, Func<bool> isChecked, Func<bool> isEnabled, bool isSeparator, bool isSubmenu)
        {
            //== 0 은 TrackPopupMenu 가 "선택 없음" 으로 돌려주는 값이라 1 부터 씁니다. 메뉴 명령 ID 는 16 비트라 넘치면 처음으로 돌아갑니다.
            int id;
            do
            {
                _nextId = _nextId >= 0xFFFF ? 1 : _nextId + 1;
                id = _nextId;
            }
            while (ItemById.ContainsKey(id));

            DesktopTrayItem item = new DesktopTrayItem(id, label, onClick, isChecked, isEnabled, isSeparator, isSubmenu);
            ItemById[id] = item;
            return item;
        }

        internal static void Unregister(DesktopTrayItem item)
        {
            if (ItemById.TryGetValue(item.Id, out DesktopTrayItem registered) && ReferenceEquals(registered, item))
            {
                ItemById.Remove(item.Id);
            }
        }

        internal static void RemoveRoot(DesktopTrayItem item)
        {
            if (!CustomItems.Remove(item))
            {
                BuiltInItems.Remove(item);
            }
        }

        internal static void MarkStructureDirty()
        {
            _isStructureDirty = true;
        }

        //== 앱 종료나 DesktopWindow 정리 때 부릅니다. 항목은 남기고(다음 DesktopWindow 가 쓸 수 있게) 아이콘과 대기 중인 클릭만 비웁니다.
        internal static void Shutdown()
        {
            _isVisible = false;
            lock (CommandLock)
            {
                PendingCommands.Clear();
            }

            Interlocked.Exchange(ref _pendingLeftClicks, 0);
            Interlocked.Exchange(ref _iconFailedFlag, 0);
            _iconFailedNotified = false;
        }

        //== 메뉴 클릭 처리기를 돌리는 숨은 컴포넌트를 만듭니다. DesktopWindow 가 꺼져 있어도 메뉴(특히 종료)가 동작해야 하기 때문입니다.
        internal static void EnsurePump()
        {
            if (_pump != null || !Application.isPlaying)
            {
                return;
            }

            GameObject host = new GameObject("CocoaLib.DesktopTrayPump") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
            UnityEngine.Object.DontDestroyOnLoad(host);
            _pump = host.AddComponent<DesktopTrayPump>();
        }

        internal static void DetachPump(DesktopTrayPump pump)
        {
            if (ReferenceEquals(_pump, pump))
            {
                _pump = null;
            }
        }

        #endregion

        #region Private Methods

        private static DesktopTrayItem AddRoot(DesktopTrayItem item, List<DesktopTrayItem> list)
        {
            EnsurePump();
            list.Add(item);
            MarkStructureDirty();
            return item;
        }

        private static string ResolveIconPath(string iconPath)
        {
            if (string.IsNullOrEmpty(iconPath))
            {
                return string.Empty;
            }

            return System.IO.Path.IsPathRooted(iconPath) ? iconPath : System.IO.Path.Combine(Application.streamingAssetsPath, iconPath);
        }

        private static void PushTrayState()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            DesktopMessageThread.SetTray(_isVisible, _tooltip, _iconPath);
#endif
        }

        private static void DrainCommands()
        {
            int leftClicks = Interlocked.Exchange(ref _pendingLeftClicks, 0);
            for (int i = 0; i < leftClicks; i++)
            {
                try
                {
                    LeftClicked?.Invoke();
                }
                catch (Exception exception)
                {
                    Log.Error($"[DesktopTray] 왼쪽 클릭 처리 중 예외.\n{exception}");
                }
            }

            lock (CommandLock)
            {
                if (PendingCommands.Count == 0)
                {
                    return;
                }

                DrainBuffer.AddRange(PendingCommands);
                PendingCommands.Clear();
            }

            for (int i = 0; i < DrainBuffer.Count; i++)
            {
                //== 메뉴를 띄운 뒤 항목이 빠졌거나 비활성으로 바뀌었으면 무시합니다.
                if (!ItemById.TryGetValue(DrainBuffer[i], out DesktopTrayItem item) || item.IsRemoved || item.OnClick == null || !item.EvaluateEnabled())
                {
                    continue;
                }

                try
                {
                    item.OnClick();
                }
                catch (Exception exception)
                {
                    Log.Error($"[DesktopTray] '{item.Label}' 처리 중 예외.\n{exception}");
                }
            }

            DrainBuffer.Clear();
            MarkStructureDirty();
        }

        private static void RefreshSnapshot(bool force)
        {
            ScratchStates.Clear();
            CollectStates(CustomItems, ScratchStates);
            CollectStates(BuiltInItems, ScratchStates);

            if (!force && SameStates(ScratchStates, LastStates))
            {
                return;
            }

            LastStates.Clear();
            LastStates.AddRange(ScratchStates);

            List<DesktopTrayMenuEntry> entries = new List<DesktopTrayMenuEntry>(CustomItems.Count + BuiltInItems.Count + 1);
            AppendEntries(CustomItems, entries);
            if (CustomItems.Count > 0 && BuiltInItems.Count > 0)
            {
                entries.Add(new DesktopTrayMenuEntry(0, null, true, false, true, null));
            }

            AppendEntries(BuiltInItems, entries);

            DesktopTrayMenuSnapshot snapshot = new DesktopTrayMenuSnapshot(entries.ToArray());
            Volatile.Write(ref _snapshot, snapshot);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            DesktopMessageThread.SetMenu(snapshot);
#endif
        }

        //== 항목마다 체크(1)·활성(2) 비트를 순서대로 모읍니다. 구조가 같을 때만 비교하므로 구조가 바뀌면 force 로 다시 만듭니다.
        private static void CollectStates(List<DesktopTrayItem> items, List<int> states)
        {
            for (int i = 0; i < items.Count; i++)
            {
                DesktopTrayItem item = items[i];
                if (item.IsSeparator)
                {
                    continue;
                }

                states.Add((item.EvaluateChecked() ? 1 : 0) | (item.EvaluateEnabled() ? 2 : 0));
                if (item.Children != null)
                {
                    CollectStates(item.Children, states);
                }
            }
        }

        private static bool SameStates(List<int> a, List<int> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static void AppendEntries(List<DesktopTrayItem> items, List<DesktopTrayMenuEntry> entries)
        {
            for (int i = 0; i < items.Count; i++)
            {
                entries.Add(BuildEntry(items[i]));
            }
        }

        private static DesktopTrayMenuEntry BuildEntry(DesktopTrayItem item)
        {
            if (item.IsSeparator)
            {
                return new DesktopTrayMenuEntry(item.Id, null, true, false, true, null);
            }

            DesktopTrayMenuEntry[] children = null;
            if (item.Children != null)
            {
                children = new DesktopTrayMenuEntry[item.Children.Count];
                for (int i = 0; i < children.Length; i++)
                {
                    children[i] = BuildEntry(item.Children[i]);
                }
            }

            return new DesktopTrayMenuEntry(item.Id, item.Label, false, item.EvaluateChecked(), item.EvaluateEnabled(), children);
        }

        //== 도메인 리로드를 끈 에디터(Enter Play Mode Options)에서 이전 플레이의 항목과 클릭이 남지 않게 비웁니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            CustomItems.Clear();
            BuiltInItems.Clear();
            ItemById.Clear();
            LastStates.Clear();
            ScratchStates.Clear();
            lock (CommandLock)
            {
                PendingCommands.Clear();
            }

            DrainBuffer.Clear();
            _pendingLeftClicks = 0;
            _iconFailedFlag = 0;
            _iconFailedNotified = false;
            IconFailedChanged = null;
            _nextId = 0;
            _isStructureDirty = true;
            _nextStateRefresh = 0f;
            _snapshot = DesktopTrayMenuSnapshot.Empty;
            _isVisible = false;
            _tooltip = string.Empty;
            _iconPath = string.Empty;
            _pump = null;
            LeftClicked = null;
        }

        #endregion
    }
}
