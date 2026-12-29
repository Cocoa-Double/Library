using Mono.Cecil;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>주입 후보 하나의 판단입니다.</summary>
    public sealed class HotfixCandidate
    {
        public HotfixCandidate(MethodDefinition method, bool selected, string reason)
        {
            Method = method;
            Selected = selected;
            Reason = reason;
        }

        public MethodDefinition Method { get; }

        /// <summary>주입할지.</summary>
        public bool Selected { get; }

        /// <summary>빼는 이유(Selected 가 false 일 때). Selected 인데 값이 있으면 주입은 하되 경고할 내용입니다(Burst 가 부르는 메서드에 [Hotfixable] 을 직접 붙임 등).</summary>
        public string Reason { get; }
    }
}
