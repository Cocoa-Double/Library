namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// 언어 폰트를 바꾼 뒤 이전 폰트를 붙잡은 TMP 글자를 어디까지 정리할지 정합니다. LocalizedFonts.StaleTextCleanup 에 씁니다.
    /// </summary>
    /// <remarks>
    /// 정리는 씬의 TMP 글자를 한 번 훑으므로 비용이 있습니다. 정리하지 않으면 이전 폰트가 메모리에서 내려가지 않거나(Resources),
    /// 번들이 내려간 폰트를 글자가 계속 가리킬 수 있습니다(Addressables).
    /// </remarks>
    public enum StaleTextCleanup
    {
        /// <summary>정리하지 않습니다. 모든 글자에 AutoLocalizedFont 를 붙였고 꺼진 글자가 없다고 확신할 때만 쓰세요.</summary>
        None = 0,

        /// <summary>켜진 글자만 새 폰트로 옮깁니다. 꺼진 글자의 내부 캐시는 건드리지 않습니다(리플렉션 없음).</summary>
        ActiveOnly = 1,

        /// <summary>켜진 글자를 옮기고, 꺼진 글자와 서브메시의 내부 캐시까지 리플렉션으로 비웁니다. 기본값입니다.</summary>
        IncludeInactive = 2
    }
}
