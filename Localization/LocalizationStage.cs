namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// Localizer 의 초기화와 언어 전환이 지금 어느 단계에 있는지 나타냅니다.
    /// </summary>
    /// <remarks>
    /// 값은 로딩 화면 문구를 고르는 데 쓰라고 명시적으로 고정했습니다. 순서는 실제 진행 순서와 같지만, 언어 전환은 Settings 와 Language 단계를 건너뜁니다.
    /// </remarks>
    public enum LocalizationStage
    {
        /// <summary>아직 아무 작업도 시작하지 않았습니다.</summary>
        None = 0,

        /// <summary>Unity Localization 설정(LocalizationSettings.InitializationOperation)을 기다리는 중입니다.</summary>
        Settings = 1,

        /// <summary>저장된 선택, 기기 언어, 대체 언어 순서로 시작 언어를 고르는 중입니다.</summary>
        Language = 2,

        /// <summary>등록된 ILanguagePreparer 가 폰트 같은 언어별 리소스를 준비하는 중입니다.</summary>
        Prepare = 3,

        /// <summary>미리 캐싱 모드에서 문자열 테이블을 읽어 사전으로 펼치는 중입니다.</summary>
        Tables = 4,

        /// <summary>현재 언어를 바로 쓸 수 있습니다.</summary>
        Ready = 5
    }
}
