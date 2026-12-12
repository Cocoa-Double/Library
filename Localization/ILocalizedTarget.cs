namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 언어가 적용될 때 Localizer 가 직접 알리는 UI 컴포넌트의 계약입니다. CocoaLib.Localization.UI 어셈블리의 컴포넌트만 씁니다.
    /// </summary>
    /// <remarks>
    /// 컴포넌트마다 공개 정적 이벤트(LanguageChanged)에 += / -= 하면 Delegate.Combine 과 Remove 가 구독자 수에 비례하는 새 델리게이트를 매번 만듭니다.
    /// 목록 칸처럼 수백 개가 켜지고 꺼지면 씬 로드가 O(N²) 이 되고 가비지가 쌓입니다.
    /// 그래서 Localizer 가 대상 목록을 직접 들고, 각 대상이 자기 번호(TargetIndex)를 기억해 등록과 해제를 O(1)(swap-remove)로 처리합니다.
    /// 게임 코드는 계속 공개 이벤트를 쓰면 됩니다.
    /// </remarks>
    internal interface ILocalizedTarget
    {
        /// <summary>Localizer 목록 안의 자리. 등록되지 않았으면 -1 이어야 합니다. Localizer 만 바꿉니다.</summary>
        int TargetIndex { get; set; }

        /// <summary>언어가 적용됐을 때 불립니다. initialized 는 초기화의 첫 적용이면 true, 언어 전환이면 false 입니다.</summary>
        void OnLanguageApplied(bool initialized);
    }
}
