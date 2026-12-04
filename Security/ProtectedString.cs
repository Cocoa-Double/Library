using System;
using UnityEngine;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 메모리에 평문으로 두지 않는 string 입니다. 쿠폰 코드나 내부 식별자처럼 검색해 고치면 안 되는 문자열에 씁니다.
    /// </summary>
    /// <remarks>
    /// 문자마다 키에서 뽑은 다른 값으로 XOR 마스크를 씌워 int 배열로 보관합니다. char 배열로 두면 마스크된 문자가 짝 없는 서로게이트가 되어
    /// JSON 과 UTF-8 로 저장하는 동안 깨질 수 있어 int 로 둡니다. null 과 빈 문자열을 구분해 보관합니다.
    /// 평문 미끼와 감지 방식, 한계는 ProtectedInt 와 같습니다. 감지 정보에는 평문 대신 길이만 남깁니다.
    /// <para>
    /// 읽을 때마다 새 string 을 만들므로 매 프레임 읽는 곳에서는 지역 변수에 받아 두고 쓰세요.
    /// 읽어 낸 string 과 미끼는 평문이라 메모리에 남습니다. 보관 중인 값의 진짜 사본을 숨기는 것이지, 문자열 내용 자체를 비밀로 지키는 것은 아닙니다.
    /// </para>
    /// <para>
    /// string 의 == 는 한쪽이 string 일 때만 쓸 수 있습니다. ProtectedString 끼리는 Equals 로 비교하세요.
    /// </para>
    /// </remarks>
    [Serializable]
    public struct ProtectedString : IEquatable<ProtectedString>
    {
        #region Fields

        [SerializeField] private long _key;
        [SerializeField] private int[] _masked;

        //== Unity 직렬화는 null 배열을 빈 배열로 되돌리므로, null 여부를 따로 보관합니다.
        [SerializeField] private bool _hasValue;

        //== 메모리 검색기에 걸리라고 두는 평문 미끼. 역직렬화 직후에도 바로 검사할 수 있도록 함께 직렬화합니다.
        [SerializeField] private string _decoy;

        #endregion

        #region Properties

        /// <summary>실제 값. 읽을 때마다 새 string 을 만들고 미끼를 검사합니다. 쓸 때 키를 새로 뽑습니다.</summary>
        public string Value
        {
            get { return Read(); }
            set { this = new ProtectedString(value); }
        }

        #endregion

        #region Constructors

        public ProtectedString(string value)
        {
            _key = ProtectedKey.NextLong();
            _masked = Mask(value, _key);
            _hasValue = value != null;
            _decoy = value;
        }

        #endregion

        #region Public API

        /// <summary>값은 그대로 두고 키만 새로 뽑아, 오래 머무는 값의 메모리 무늬를 바꿉니다.</summary>
        public void RandomizeKey()
        {
            string value = Unmask(_masked, _hasValue, _key);
            _key = ProtectedKey.NextLong();
            _masked = Mask(value, _key);
        }

        /// <summary>
        /// 미끼가 실제 값과 어긋났는지 신고 없이 확인합니다. TamperDetector.Detected 를 받은 뒤 어느 값이 고쳐졌는지 찾을 때 씁니다.
        /// </summary>
        /// <remarks>real 과 decoy 는 평문입니다. 서버로 보낼 때는 필요한 만큼만 담으세요.</remarks>
        /// <param name="real">마스크에서 되돌린 실제 값.</param>
        /// <param name="decoy">미끼 값. 고쳐졌다면 치트 도구가 써넣은 값입니다.</param>
        /// <returns>어긋났으면 true.</returns>
        public bool TryGetTampered(out string real, out string decoy)
        {
            real = Unmask(_masked, _hasValue, _key);
            decoy = _decoy;
            return !DecoyMatches(real, decoy);
        }

        public bool Equals(ProtectedString other)
        {
            return string.Equals(Read(), other.Read(), StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is ProtectedString other && Equals(other);
        }

        public override int GetHashCode()
        {
            string value = Read();
            return value != null ? value.GetHashCode() : 0;
        }

        public override string ToString()
        {
            return Read() ?? string.Empty;
        }

        #endregion

        #region Operators

        public static implicit operator ProtectedString(string value)
        {
            return new ProtectedString(value);
        }

        public static implicit operator string(ProtectedString protectedValue)
        {
            return protectedValue.Read();
        }

        #endregion

        #region Private Helpers

        private string Read()
        {
            string value = Unmask(_masked, _hasValue, _key);

            //== 검색기로 찾은 평문(미끼)을 고치면 마스크 값과 어긋납니다. 평문은 신고로 새지 않도록 길이만 남깁니다.
            if (!DecoyMatches(value, _decoy))
            {
                TamperDetector.Report(nameof(ProtectedString), DescribeLength(value), DescribeLength(_decoy));
            }

            return value;
        }

        //== 유니티 직렬화는 string 필드의 null 을 빈 문자열로 저장합니다. 값이 null 이면 미끼가 빈 문자열이어도 정상으로 봅니다.
        private static bool DecoyMatches(string value, string decoy)
        {
            if (value == null)
            {
                return string.IsNullOrEmpty(decoy);
            }

            return string.Equals(value, decoy, StringComparison.Ordinal);
        }

        private static string DescribeLength(string value)
        {
            return value == null ? "null" : $"length {value.Length}";
        }

        private static int[] Mask(string value, long key)
        {
            if (value == null)
            {
                return null;
            }

            int[] masked = new int[value.Length];
            for (int i = 0; i < value.Length; i++)
            {
                masked[i] = value[i] ^ CharKey(key, i);
            }

            return masked;
        }

        private static string Unmask(int[] masked, bool hasValue, long key)
        {
            if (!hasValue)
            {
                return null;
            }

            if (masked == null || masked.Length == 0)
            {
                return string.Empty;
            }

            char[] plain = new char[masked.Length];
            for (int i = 0; i < masked.Length; i++)
            {
                plain[i] = (char)((masked[i] ^ CharKey(key, i)) & 0xFFFF);
            }

            return new string(plain);
        }

        //== 64비트 키를 돌려 쓰고 위치값을 섞어, 같은 문자가 반복돼도 마스크 값이 반복되지 않게 합니다.
        //== 에디터 드로어(ProtectedValueDrawer)도 같은 규칙을 씁니다. 바꾸면 함께 바꾸세요.
        private static int CharKey(long key, int index)
        {
            return unchecked((int)(key >> ((index & 1) * 32)) ^ (index * (int)0x9E3779B9));
        }

        #endregion
    }
}
