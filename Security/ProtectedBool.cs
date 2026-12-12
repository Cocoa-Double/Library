using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 메모리에 평문으로 두지 않는 bool 입니다. 구매 여부, 해금 여부처럼 뒤집기만 하면 되는 값에 씁니다.
    /// </summary>
    /// <remarks>
    /// bool 은 0 과 1 뿐이라 그대로 두면 검색이 쉬우므로, 무작위 수의 가장 낮은 비트에만 값을 싣고 키로 XOR 해 보관합니다.
    /// 그래서 참이든 거짓이든 값마다, 쓸 때마다 메모리 내용이 달라집니다. 평문 미끼와 감지 방식, 한계는 ProtectedInt 와 같습니다.
    /// </remarks>
    [Serializable]
    public struct ProtectedBool : IEquatable<ProtectedBool>
    {
        #region Fields

        [SerializeField] private int _key;
        [SerializeField] private int _masked;

        //== 메모리 검색기에 걸리라고 두는 평문 미끼. 역직렬화 직후에도 바로 검사할 수 있도록 함께 직렬화합니다.
        [SerializeField] private bool _decoy;

        #endregion

        #region Properties

        /// <summary>실제 값. 읽을 때 미끼를 검사하고, 쓸 때 키를 새로 뽑습니다.</summary>
        public bool Value
        {
            get { return Read(); }
            set { this = new ProtectedBool(value); }
        }

        #endregion

        #region Constructors

        public ProtectedBool(bool value)
        {
            //== 키와 잡음을 한 번 뽑은 64비트에서 나눠 써, 쓰기마다 난수를 한 번만 뽑습니다.
            _key = ProtectedKey.NextInt(out int noise);
            _masked = Mask(value, _key, noise);
            _decoy = value;
        }

        #endregion

        #region Public API

        /// <summary>값은 그대로 두고 키만 새로 뽑아, 오래 머무는 값의 메모리 무늬를 바꿉니다.</summary>
        public void RandomizeKey()
        {
            bool value = Unmask(_masked, _key);
            _key = ProtectedKey.NextInt(out int noise);
            _masked = Mask(value, _key, noise);
        }

        /// <summary>
        /// 미끼가 실제 값과 어긋났는지 신고 없이 확인합니다. TamperDetector.Detected 를 받은 뒤 어느 값이 고쳐졌는지 찾을 때 씁니다.
        /// </summary>
        /// <param name="real">마스크에서 되돌린 실제 값.</param>
        /// <param name="decoy">미끼 값. 고쳐졌다면 치트 도구가 써넣은 값입니다.</param>
        /// <returns>어긋났으면 true.</returns>
        public bool TryGetTampered(out bool real, out bool decoy)
        {
            bool value = Unmask(_masked, _key);
            real = value;
            decoy = _decoy;
            return value != _decoy;
        }

        public bool Equals(ProtectedBool other)
        {
            return Read() == other.Read();
        }

        public override bool Equals(object obj)
        {
            return obj is ProtectedBool other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Read().GetHashCode();
        }

        public override string ToString()
        {
            return Read().ToString();
        }

        #endregion

        #region Operators

        public static implicit operator ProtectedBool(bool value)
        {
            return new ProtectedBool(value);
        }

        public static implicit operator bool(ProtectedBool protectedValue)
        {
            return protectedValue.Read();
        }

        //== == 와 != 는 정의하지 않습니다. 양쪽이 bool 로 변환되어 언어 기본 비교를 씁니다.

        #endregion

        #region Private Helpers

        //== 읽기는 매 프레임 여러 번 불릴 수 있어 짧게 유지하고 인라인을 요청합니다. 감지 경로는 ReportTampered 로 떼어 둡니다.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Read()
        {
            bool value = Unmask(_masked, _key);

            //== 검색기로 찾은 평문(미끼)을 고치면 마스크 값과 어긋납니다.
            if (_decoy != value)
            {
                ReportTampered(value, _decoy);
            }

            return value;
        }

        //== 변조를 발견했을 때만 지나는 경로입니다. Read 를 작게 두려고 인라인하지 않습니다.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReportTampered(bool real, bool decoy)
        {
            TamperDetector.Report(nameof(ProtectedBool), real, decoy);
        }

        //== 무작위 수의 가장 낮은 비트를 값으로 바꿔 키로 XOR 합니다. 나머지 비트는 매번 달라 참과 거짓의 무늬가 고정되지 않습니다.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Mask(bool value, int key, int noise)
        {
            return ((noise & ~1) | (value ? 1 : 0)) ^ key;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Unmask(int masked, int key)
        {
            return ((masked ^ key) & 1) != 0;
        }

        #endregion
    }
}
