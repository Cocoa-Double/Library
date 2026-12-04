using System;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 메모리 변조를 감지한 순간의 정보입니다.
    /// </summary>
    public readonly struct TamperInfo
    {
        #region Fields

        private readonly string _valueType;
        private readonly string _location;
        private readonly string _detail;
        private readonly DateTime _detectedAtUtc;

        #endregion

        #region Properties

        /// <summary>변조된 값의 타입 이름. 예: ProtectedInt</summary>
        public string ValueType
        {
            get { return _valueType ?? string.Empty; }
        }

        /// <summary>그 값을 읽던 메서드. 예: Wallet.get_Gold. 알 수 없으면 "unknown" 입니다.</summary>
        public string Location
        {
            get { return _location ?? string.Empty; }
        }

        /// <summary>실제 값과 미끼 값 같은 세부 내용.</summary>
        public string Detail
        {
            get { return _detail ?? string.Empty; }
        }

        /// <summary>감지한 시각(UTC).</summary>
        public DateTime DetectedAtUtc
        {
            get { return _detectedAtUtc; }
        }

        #endregion

        #region Constructors

        public TamperInfo(string valueType, string location, string detail, DateTime detectedAtUtc)
        {
            _valueType = valueType;
            _location = location;
            _detail = detail;
            _detectedAtUtc = detectedAtUtc;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return $"{ValueType} at {Location}: {Detail}";
        }

        #endregion
    }
}
