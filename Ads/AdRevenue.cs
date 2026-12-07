namespace Cocoa.Lib.Ads
{
    /// <summary>
    /// 광고 노출 한 번으로 생긴 매출 정보입니다. 어트리뷰션(AppsFlyer, Adjust)이나 분석 도구로 넘길 때 씁니다.
    /// </summary>
    public readonly struct AdRevenue
    {
        #region Fields

        private readonly string _provider;
        private readonly string _network;
        private readonly string _adUnitId;
        private readonly string _format;
        private readonly string _placement;
        private readonly double _revenue;
        private readonly string _currency;

        #endregion

        #region Properties

        /// <summary>미디에이션 공급자 이름. 예: AppLovinMAX</summary>
        public string Provider
        {
            get { return _provider ?? string.Empty; }
        }

        /// <summary>실제로 광고를 낸 네트워크 이름.</summary>
        public string Network
        {
            get { return _network ?? string.Empty; }
        }

        /// <summary>광고 단위 ID.</summary>
        public string AdUnitId
        {
            get { return _adUnitId ?? string.Empty; }
        }

        /// <summary>공급자가 알려 준 광고 형식 이름. 예: REWARDED</summary>
        public string Format
        {
            get { return _format ?? string.Empty; }
        }

        /// <summary>배치 위치.</summary>
        public string Placement
        {
            get { return _placement ?? string.Empty; }
        }

        /// <summary>매출액.</summary>
        public double Revenue
        {
            get { return _revenue; }
        }

        /// <summary>통화 코드. 예: USD</summary>
        public string Currency
        {
            get { return _currency ?? string.Empty; }
        }

        #endregion

        #region Constructors

        public AdRevenue(string provider, string network, string adUnitId, string format, string placement, double revenue, string currency)
        {
            _provider = provider;
            _network = network;
            _adUnitId = adUnitId;
            _format = format;
            _placement = placement;
            _revenue = revenue;
            _currency = currency;
        }

        #endregion
    }
}
