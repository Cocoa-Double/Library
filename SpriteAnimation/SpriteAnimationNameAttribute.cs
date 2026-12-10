using UnityEngine;

namespace Cocoa.Lib.SpriteAnimation
{
    /// <summary>
    /// string 필드를 스프라이트 애니메이션 이름으로 표시합니다. 같은 오브젝트의 시트에서 애니메이션을 고르는 드롭다운이 붙습니다.
    /// </summary>
    /// <remarks>
    /// <code>
    /// [SpriteAnimationName] [SerializeField] private string _idle;
    /// </code>
    /// 시트는 sheetField 로 이름을 준 같은 깊이의 필드, 같은 객체의 _sheet 필드, 같은 오브젝트의 애니메이터 컴포넌트 순서로 찾습니다.
    /// </remarks>
    public sealed class SpriteAnimationNameAttribute : PropertyAttribute
    {
        /// <summary>시트를 담은 같은 깊이의 필드 이름. 비우면 같은 객체의 _sheet, 같은 오브젝트의 애니메이터에서 찾습니다.</summary>
        public string SheetField { get; }

        public SpriteAnimationNameAttribute(string sheetField = null)
        {
            SheetField = sheetField;
        }
    }
}
