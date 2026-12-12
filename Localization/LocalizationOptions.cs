namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// Localizer.InitializeAsync 에 넘기는 설정입니다. 넘기지 않으면 기본값으로 만든 인스턴스를 씁니다.
    /// </summary>
    /// <remarks>
    /// Localizer 는 이 객체를 복사하지 않고 그대로 들고 있다가 언어를 전환할 때도 다시 읽습니다. 초기화 뒤에는 값을 바꾸지 마세요.
    /// PreloadTables 와 PreloadFallback 은 COCOALIB_LOCALIZATION_PRELOAD 가 정의됐을 때만 존재합니다. 필요할 때 조회 모드에서 쓰면 컴파일 오류가 나서, 효과 없는 설정을 넣어 두는 실수를 막습니다.
    /// </remarks>
    public sealed class LocalizationOptions
    {
        #region Constants

        /// <summary>SelectionKey 의 기본값.</summary>
        public const string DefaultSelectionKey = "Cocoa.Lib.Localization.Selected";

        #endregion

        #region Properties

        //== 설정 객체라 auto-property 로 둡니다.

        /// <summary>
        /// 저장된 선택도, 기기 언어도 쓸 수 없을 때 고를 언어 코드. 기본값은 "en" 입니다.
        /// 미리 캐싱 모드에서는 현재 언어에 없거나 비어 있는 문자열을 이 언어에서 찾습니다.
        /// </summary>
        public string FallbackCode { get; set; } = "en";

        /// <summary>SetLanguageAsync 로 바꾼 언어를 PlayerPrefs 에 저장하고 다음 실행 때 먼저 고를지. 기본값은 true 입니다.</summary>
        /// <remarks>초기화 때 자동으로 고른 언어(기기 언어, 대체 언어)는 저장하지 않습니다. 저장하면 사용자가 기기 언어를 바꿔도 따라가지 못하기 때문입니다.</remarks>
        public bool SaveSelection { get; set; } = true;

        /// <summary>선택한 언어 코드를 저장할 PlayerPrefs 키. 비어 있으면 DefaultSelectionKey 를 씁니다.</summary>
        public string SelectionKey { get; set; } = DefaultSelectionKey;

#if COCOALIB_LOCALIZATION_PRELOAD
        /// <summary>
        /// 미리 읽어 둘 문자열 테이블 이름(Table Collection 이름). null 이거나 비어 있으면 현재 언어의 모든 문자열 테이블을 읽습니다.
        /// </summary>
        /// <remarks>여기 없는 테이블을 Get 으로 찾으면 키를 그대로 돌려주고 경고합니다. 대사처럼 큰 테이블은 빼고 필요할 때 읽는 LocalizedString 으로 다루는 것을 권합니다.</remarks>
        public string[] PreloadTables { get; set; }

        /// <summary>
        /// FallbackCode 언어의 테이블도 함께 읽어, 현재 언어에 없거나 빈 문자열을 그 언어 값으로 채울지. 기본값은 true 입니다.
        /// </summary>
        /// <remarks>현재 언어가 대체 언어와 같으면 한 번만 읽습니다. 끄면 메모리와 로딩 시간이 줄지만 번역이 빠진 키는 키 이름이 그대로 보입니다.</remarks>
        public bool PreloadFallback { get; set; } = true;
#endif

        #endregion
    }
}
