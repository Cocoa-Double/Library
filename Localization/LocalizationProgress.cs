namespace Cocoa.Lib.Localization
{
    /// <summary>
    /// Localizer 작업 하나(초기화 또는 언어 전환)의 진행 상황입니다.
    /// </summary>
    /// <remarks>
    /// Value 는 작업 전체를 0~1 로 본 값이며, 한 작업 안에서는 줄어들지 않습니다. 단계마다 0 부터 다시 세지 않으므로 로딩 막대에 그대로 넣으면 됩니다.
    /// Detail 은 지금 다루는 대상의 이름(테이블 이름, 준비기 타입 이름)이며 없으면 빈 문자열입니다.
    /// </remarks>
    public readonly struct LocalizationProgress
    {
        #region Fields

        private readonly LocalizationStage _stage;
        private readonly float _value;
        private readonly string _detail;

        #endregion

        #region Properties

        /// <summary>지금 진행 중인 단계.</summary>
        public LocalizationStage Stage
        {
            get { return _stage; }
        }

        /// <summary>작업 전체의 진행률(0~1).</summary>
        public float Value
        {
            get { return _value; }
        }

        /// <summary>지금 다루는 대상의 이름. 예: 테이블 이름 "UI", 준비기 타입 이름 "FontPreparer".</summary>
        public string Detail
        {
            get { return _detail ?? string.Empty; }
        }

        #endregion

        #region Constructors

        public LocalizationProgress(LocalizationStage stage, float value, string detail)
        {
            _stage = stage;
            _value = value;
            _detail = detail;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return string.IsNullOrEmpty(_detail) ? $"{_stage} {_value:P0}" : $"{_stage} {_value:P0} ({_detail})";
        }

        #endregion
    }
}
