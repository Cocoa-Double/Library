using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 트레이 메뉴 항목 하나. DesktopTray.AddItem, AddSeparator, AddSubmenu 가 돌려줍니다.
    /// </summary>
    /// <remarks>
    /// 항목 객체는 메인 스레드에서만 다룹니다. 체크 여부와 활성 여부는 함수로 받아 메인 스레드에서 주기적으로 평가하고, 그 결과를 트레이 스레드가 메뉴를 띄울 때 씁니다.
    /// 그래서 함수 안에서 유니티 API 를 써도 안전합니다. 다만 0.25 초마다 불리므로 가볍게 유지하세요.
    /// </remarks>
    public sealed class DesktopTrayItem
    {
        #region Fields

        private string _label;
        private bool _isRemoved;

        internal readonly int Id;
        internal readonly Action OnClick;
        internal readonly Func<bool> IsCheckedFunc;
        internal readonly Func<bool> IsEnabledFunc;
        internal readonly bool IsSeparator;
        internal readonly List<DesktopTrayItem> Children;
        internal DesktopTrayItem Parent;

        #endregion

        #region Constructors

        internal DesktopTrayItem(int id, string label, Action onClick, Func<bool> isChecked, Func<bool> isEnabled, bool isSeparator, bool isSubmenu)
        {
            Id = id;
            _label = label ?? string.Empty;
            OnClick = onClick;
            IsCheckedFunc = isChecked;
            IsEnabledFunc = isEnabled;
            IsSeparator = isSeparator;
            Children = isSubmenu ? new List<DesktopTrayItem>() : null;
        }

        #endregion

        #region Properties

        /// <summary>표시 문구. 바꾸면 다음 갱신 때 메뉴에 반영됩니다.</summary>
        public string Label
        {
            get { return _label; }
            set
            {
                string next = value ?? string.Empty;
                if (next == _label)
                {
                    return;
                }

                _label = next;
                DesktopTray.MarkStructureDirty();
            }
        }

        /// <summary>하위 메뉴인지.</summary>
        public bool IsSubmenu
        {
            get { return Children != null; }
        }

        /// <summary>Remove 로 빠졌는지.</summary>
        public bool IsRemoved
        {
            get { return _isRemoved; }
        }

        #endregion

        #region Public Methods

        /// <summary>하위 메뉴에 항목을 더합니다. 하위 메뉴가 아니면 예외입니다.</summary>
        public DesktopTrayItem AddItem(string label, Action onClick, Func<bool> isChecked = null, Func<bool> isEnabled = null)
        {
            return AddChild(DesktopTray.CreateItem(label, onClick, isChecked, isEnabled, false, false));
        }

        /// <summary>하위 메뉴에 구분선을 더합니다.</summary>
        public DesktopTrayItem AddSeparator()
        {
            return AddChild(DesktopTray.CreateItem(null, null, null, null, true, false));
        }

        /// <summary>하위 메뉴 안에 하위 메뉴를 더합니다.</summary>
        public DesktopTrayItem AddSubmenu(string label, Func<bool> isEnabled = null)
        {
            return AddChild(DesktopTray.CreateItem(label, null, null, isEnabled, false, true));
        }

        /// <summary>메뉴에서 뺍니다. 하위 메뉴면 그 안의 항목도 함께 빠집니다.</summary>
        public void Remove()
        {
            if (_isRemoved)
            {
                return;
            }

            if (Parent != null)
            {
                Parent.Children.Remove(this);
                Parent = null;
            }
            else
            {
                DesktopTray.RemoveRoot(this);
            }

            MarkRemoved();
            DesktopTray.MarkStructureDirty();
        }

        #endregion

        #region Internal Methods

        internal bool EvaluateChecked()
        {
            return Evaluate(IsCheckedFunc, false);
        }

        internal bool EvaluateEnabled()
        {
            return Evaluate(IsEnabledFunc, true);
        }

        internal void MarkRemoved()
        {
            _isRemoved = true;
            DesktopTray.Unregister(this);
            if (Children == null)
            {
                return;
            }

            for (int i = 0; i < Children.Count; i++)
            {
                Children[i].MarkRemoved();
            }
        }

        #endregion

        #region Private Methods

        private DesktopTrayItem AddChild(DesktopTrayItem child)
        {
            if (Children == null)
            {
                throw new InvalidOperationException($"'{_label}' 은 하위 메뉴가 아니라 항목을 더할 수 없습니다. DesktopTray.AddSubmenu 로 만든 항목에만 더하세요.");
            }

            child.Parent = this;
            Children.Add(child);
            DesktopTray.MarkStructureDirty();
            return child;
        }

        private static bool Evaluate(Func<bool> func, bool fallback)
        {
            if (func == null)
            {
                return fallback;
            }

            try
            {
                return func();
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        #endregion
    }
}
