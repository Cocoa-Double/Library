using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 메모리에 평문으로 두지 않는 double 입니다. 재화, 능력치처럼 메모리 검색기로 찾아 고치기 쉬운 값에 씁니다.
    /// </summary>
    /// <remarks>
    /// 실제 값은 무작위 키로 XOR 마스크를 씌워 보관하고, 값을 쓸 때마다 키를 새로 뽑아 메모리 무늬를 바꿉니다.
    /// 그 옆에 평문 미끼를 함께 둡니다. 메모리 검색기는 이 미끼를 찾게 되고, 미끼를 고치면 읽을 때 실제 값과 어긋나 TamperDetector 로 알립니다.
    /// 실제 값은 바뀌지 않으므로 고친 값이 게임에 반영되지도 않습니다.
    /// <para>
    /// double 과 서로 암시적으로 변환되므로 <c>ProtectedDouble gold = 100; gold += 50; double total = gold;</c> 처럼 그대로 씁니다.
    /// 직렬화하면 키, 마스크 값, 미끼가 함께 저장됩니다. 저장 파일 자체를 숨기려면 세이브를 따로 암호화하세요.
    /// </para>
    /// <para>
    /// 막는 것은 평문 검색과 그 값을 고치는 시도까지입니다. 메모리 검색기의 사용자 정의 타입으로 키와 마스크 값을 XOR 해 검색하거나,
    /// 미끼와 마스크 값을 함께 맞춰 고치는 공격은 막지 못합니다. 쓰는 동안 다른 스레드가 읽으면 깨진 값을 읽으므로 메인 스레드에서만 다루세요.
    /// </para>
    /// </remarks>
    [Serializable]
    public struct ProtectedDouble : IEquatable<ProtectedDouble>, IComparable<ProtectedDouble>, IFormattable
    {
        #region Fields

        [SerializeField] private long _key;
        [SerializeField] private long _masked;

        //== 메모리 검색기에 걸리라고 두는 평문 미끼. 역직렬화 직후에도 바로 검사할 수 있도록 함께 직렬화합니다.
        [SerializeField] private double _decoy;

        #endregion

        #region Properties

        /// <summary>실제 값. 읽을 때 미끼를 검사하고, 쓸 때 키를 새로 뽑습니다.</summary>
        public double Value
        {
            get { return Read(); }
            set { this = new ProtectedDouble(value); }
        }

        #endregion

        #region Constructors

        public ProtectedDouble(double value)
        {
            _key = ProtectedKey.NextLong();
            _masked = Mask(value, _key);
            _decoy = value;
        }

        #endregion

        #region Public API

        /// <summary>값은 그대로 두고 키만 새로 뽑아, 오래 머무는 값의 메모리 무늬를 바꿉니다.</summary>
        public void RandomizeKey()
        {
            double value = Unmask(_masked, _key);
            _key = ProtectedKey.NextLong();
            _masked = Mask(value, _key);
        }

        /// <summary>
        /// 미끼가 실제 값과 어긋났는지 신고 없이 확인합니다. TamperDetector.Detected 를 받은 뒤 어느 값이 고쳐졌는지 찾을 때 씁니다.
        /// </summary>
        /// <param name="real">마스크에서 되돌린 실제 값.</param>
        /// <param name="decoy">미끼 값. 고쳐졌다면 치트 도구가 써넣은 값입니다.</param>
        /// <returns>어긋났으면 true.</returns>
        public bool TryGetTampered(out double real, out double decoy)
        {
            double value = Unmask(_masked, _key);
            real = value;
            decoy = _decoy;
            return BitConverter.DoubleToInt64Bits(value) != BitConverter.DoubleToInt64Bits(_decoy);
        }

        public bool Equals(ProtectedDouble other)
        {
            return Read().Equals(other.Read());
        }

        public override bool Equals(object obj)
        {
            return obj is ProtectedDouble other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Read().GetHashCode();
        }

        public int CompareTo(ProtectedDouble other)
        {
            return Read().CompareTo(other.Read());
        }

        public override string ToString()
        {
            return Read().ToString();
        }

        public string ToString(string format, IFormatProvider formatProvider)
        {
            return Read().ToString(format, formatProvider);
        }

        #endregion

        #region Operators

        public static implicit operator ProtectedDouble(double value)
        {
            return new ProtectedDouble(value);
        }

        public static implicit operator double(ProtectedDouble protectedValue)
        {
            return protectedValue.Read();
        }

        public static ProtectedDouble operator ++(ProtectedDouble protectedValue)
        {
            return new ProtectedDouble(protectedValue.Read() + 1);
        }

        public static ProtectedDouble operator --(ProtectedDouble protectedValue)
        {
            return new ProtectedDouble(protectedValue.Read() - 1);
        }

        //== == 와 != 는 정의하지 않습니다. 양쪽이 double 로 변환되어 언어 기본 비교를 쓰므로,
        //== <c>gold == 100</c> 을 비교할 때마다 100 을 ProtectedDouble 로 새로 만드는 비용이 들지 않습니다.

        #endregion

        #region Private Helpers

        //== 읽기는 매 프레임 여러 번 불릴 수 있어 짧게 유지하고 인라인을 요청합니다. 감지 경로는 ReportTampered 로 떼어 둡니다.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private double Read()
        {
            double value = Unmask(_masked, _key);

            //== 검색기로 찾은 평문(미끼)을 고치면 마스크 값과 어긋납니다.
            if (BitConverter.DoubleToInt64Bits(_decoy) != BitConverter.DoubleToInt64Bits(value))
            {
                ReportTampered(value, _decoy);
            }

            return value;
        }

        //== 변조를 발견했을 때만 지나는 경로입니다. Read 를 작게 두려고 인라인하지 않습니다.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReportTampered(double real, double decoy)
        {
            TamperDetector.Report(nameof(ProtectedDouble), real, decoy);
        }

        //== 비트 그대로 섞어 NaN 과 -0 도 원래 값으로 돌아옵니다.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long Mask(double value, long key)
        {
            return BitConverter.DoubleToInt64Bits(value) ^ key;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Unmask(long masked, long key)
        {
            return BitConverter.Int64BitsToDouble(masked ^ key);
        }

        #endregion
    }
}
