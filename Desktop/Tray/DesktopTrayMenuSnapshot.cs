namespace Cocoa.Lib.Desktop
{
    /// <summary>
    /// 메인 스레드가 만들어 트레이 스레드에 넘기는 메뉴 사본. 만든 뒤에는 바꾸지 않으므로 어느 스레드에서 읽어도 됩니다.
    /// </summary>
    /// <remarks>
    /// 트레이 스레드는 항목 객체나 사용자 함수를 직접 만지지 않습니다. 함수가 유니티 API 를 쓸 수 있고, 메인 스레드가 바꾸는 목록을 동시에 읽으면 안 되기 때문입니다.
    /// </remarks>
    internal sealed class DesktopTrayMenuSnapshot
    {
        public static readonly DesktopTrayMenuSnapshot Empty = new DesktopTrayMenuSnapshot(new DesktopTrayMenuEntry[0]);

        public readonly DesktopTrayMenuEntry[] Entries;

        public DesktopTrayMenuSnapshot(DesktopTrayMenuEntry[] entries)
        {
            Entries = entries ?? new DesktopTrayMenuEntry[0];
        }
    }

    /// <summary>
    /// 메뉴 사본의 항목 하나.
    /// </summary>
    internal sealed class DesktopTrayMenuEntry
    {
        public readonly int Id;
        public readonly string Label;
        public readonly bool IsSeparator;
        public readonly bool IsChecked;
        public readonly bool IsEnabled;

        //== 하위 메뉴가 아니면 null.
        public readonly DesktopTrayMenuEntry[] Children;

        public DesktopTrayMenuEntry(int id, string label, bool isSeparator, bool isChecked, bool isEnabled, DesktopTrayMenuEntry[] children)
        {
            Id = id;
            Label = label ?? string.Empty;
            IsSeparator = isSeparator;
            IsChecked = isChecked;
            IsEnabled = isEnabled;
            Children = children;
        }
    }
}
