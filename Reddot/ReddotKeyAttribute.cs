using UnityEngine;

namespace Cocoa.Lib.Reddot
{
    /// <summary>
    /// string 필드를 레드닷 키로 표시합니다. 인스펙터에 레드닷 목록 드롭다운과 설명, 부모 사슬이 붙고, 목록에 없는 키는 빨간색으로 보입니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// [ReddotKey] [SerializeField] private string _key;
    /// </code>
    /// List&lt;string&gt; 에 붙이면 요소마다 드롭다운이 붙습니다.
    /// </remarks>
    public sealed class ReddotKeyAttribute : PropertyAttribute
    {
    }
}
