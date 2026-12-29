namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>주입으로 더한 것의 개수입니다. IL2CPP 빌드 크기를 가늠하는 데 씁니다(보고서에 적음).</summary>
    public sealed class HotfixInjectionStats
    {
        /// <summary>주입한 메서드(슬롯) 수.</summary>
        public int Slots;

        /// <summary>슬롯 타입으로 쓴 고유 Func/Action 닫힌 제네릭 수.</summary>
        public int FuncActionTypes;

        /// <summary>그중 값 타입 인자가 있는 것(IL2CPP 는 값 타입 인스턴스화마다 코드를 따로 만듦).</summary>
        public int ValueTypeFuncActionTypes;

        /// <summary>만든 Sig_N 델리게이트 타입 수.</summary>
        public int SignatureTypes;

        /// <summary>접근 통로 메서드 수.</summary>
        public int Accessors;

        /// <summary>숨은 중첩 타입용 전달 메서드 수.</summary>
        public int Forwarders;

        /// <summary>더한 타입 수(슬롯, 표식, 통로 클래스, Sig_N, PreserveAttribute).</summary>
        public int AddedTypes;

        /// <summary>[Preserve] 를 붙인 멤버·타입 수.</summary>
        public int PreservedMembers;

        /// <summary>자동 주입에서 단순 메서드·자동 프로퍼티라 뺀 수.</summary>
        public int AutoExcluded;

        /// <summary>통로 범위 밖이거나 [NoHotfix]·금지 이름이라 통로를 만들지 않은 멤버 수.</summary>
        public int AccessorsSkipped;
    }
}
