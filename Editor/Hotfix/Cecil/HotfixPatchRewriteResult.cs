using System.Collections.Generic;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>재작성 결과입니다. 오류가 하나라도 있으면 서명하지 않습니다.</summary>
    public sealed class HotfixPatchRewriteResult
    {
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();

        /// <summary>대입할 슬롯(어셈블리 이름 + 슬롯 필드 + 원본 메서드).</summary>
        public readonly List<string> Patched = new List<string>();

        public bool Success
        {
            get { return Errors.Count == 0; }
        }

        public override string ToString()
        {
            return Success ? $"성공: 슬롯 {Patched.Count} 개" : "실패:\n- " + string.Join("\n- ", Errors);
        }
    }
}
