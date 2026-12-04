using System;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 감지기가 치트를 감지한 순간의 정보입니다.
    /// </summary>
    public readonly struct CheatDetection
    {
        #region Fields

        private readonly string _detector;
        private readonly double _amount;
        private readonly string _detail;
        private readonly DateTime _detectedAtUtc;

        #endregion

        #region Properties

        /// <summary>감지한 감지기 이름. 예: SpeedHack</summary>
        public string Detector
        {
            get { return _detector ?? string.Empty; }
        }

        /// <summary>감지기마다 정한 크기 값. 속도 조작은 배속, 시각 조작은 옮긴 분입니다. 직접 일으킨 감지는 0 입니다.</summary>
        public double Amount
        {
            get { return _amount; }
        }

        /// <summary>무엇이 얼마나 어긋났는지 적은 설명.</summary>
        public string Detail
        {
            get { return _detail ?? string.Empty; }
        }

        /// <summary>감지한 시각(UTC). 기기 시계 기준이라 시각 조작 중에는 틀릴 수 있습니다.</summary>
        public DateTime DetectedAtUtc
        {
            get { return _detectedAtUtc; }
        }

        #endregion

        #region Constructors

        public CheatDetection(string detector, double amount, string detail, DateTime detectedAtUtc)
        {
            _detector = detector;
            _amount = amount;
            _detail = detail;
            _detectedAtUtc = detectedAtUtc;
        }

        #endregion

        #region Public API

        public override string ToString()
        {
            return $"{Detector}: {Detail}";
        }

        #endregion
    }
}
