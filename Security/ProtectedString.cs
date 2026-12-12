using System;
using System.Runtime.CompilerServices;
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
    /// 값을 쓸 때 돌려줄 평문 사본을 미끼와 따로 하나 만들어 두고(직렬화하지 않음), 읽을 때는 마스크를 문자 단위로 풀며 미끼와 사본을 검사한 뒤 사본을 돌려주므로 할당이 없습니다.
    /// 역직렬화했거나 default 로 만든 값처럼 사본이 없으면, 새 값을 쓰거나 RandomizeKey 를 부르기 전까지 예전처럼 읽을 때마다 새 string 을 만듭니다. 비교는 길이에 비례하므로 긴 문자열을 매 프레임 읽는다면 지역 변수에 받아 두고 쓰세요.
    /// 읽어 낸 string, 사본, 미끼는 평문이라 메모리에 남습니다. 사본을 고쳐도 읽을 때 마스크와 맞춰 보므로 게임에 반영되지는 않습니다. 보관 중인 값의 진짜 사본을 숨기는 것이지, 문자열 내용 자체를 비밀로 지키는 것은 아닙니다.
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

        //== 읽을 때 돌려줄 평문 사본. 쓸 때 마스크에서 새로 풀어 만들고 직렬화하지 않습니다.
        //== 미끼를 그대로 돌려주면 검색기가 미끼를 제자리에서 고칠 때 이미 내준 참조(딕셔너리 키 등)까지 함께 바뀌므로 미끼와 다른 인스턴스를 둡니다.
        //== Read 는 구조체 복사본에서도 불리므로 이 값을 Read 안에서 채우지 않습니다. 쓰는 경로(생성자)에서만 정합니다.
        [NonSerialized] private string _plain;

        #endregion

        #region Properties

        /// <summary>실제 값. 읽을 때 미끼를 검사하고, 맞으면 할당 없이 돌려줍니다. 쓸 때 키를 새로 뽑습니다.</summary>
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

            //== 호출자가 넘긴 string 은 미끼와 같은 인스턴스이므로, 돌려줄 사본은 마스크에서 따로 풀어 만듭니다.
            _plain = Unmask(_masked, _hasValue, _key);
        }

        #endregion

        #region Public API

        /// <summary>값은 그대로 두고 키만 새로 뽑아, 오래 머무는 값의 메모리 무늬를 바꿉니다.</summary>
        public void RandomizeKey()
        {
            string value = Unmask(_masked, _hasValue, _key);
            _key = ProtectedKey.NextLong();
            _masked = Mask(value, _key);

            //== 역직렬화해 사본이 없던 값도 여기서 사본을 갖게 됩니다. value 는 마스크에서 새로 푼 인스턴스라 미끼와 다릅니다.
            _plain = value;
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
            string decoy = _decoy;
            if (!_hasValue)
            {
                //== 유니티 직렬화가 null 미끼를 빈 문자열로 되돌리므로 빈 문자열까지는 정상으로 봅니다.
                if (!string.IsNullOrEmpty(decoy))
                {
                    ReportTampered(null, decoy);
                }

                return null;
            }

            //== 마스크를 풀며 문자 단위로 미끼와 맞춰 봅니다. 할당 없이 변조를 검사합니다.
            int[] masked = _masked;
            long key = _key;
            int length = masked != null ? masked.Length : 0;
            if (decoy == null || decoy.Length != length || !MatchesMasked(masked, key, decoy))
            {
                //== 검색기로 찾은 평문(미끼)을 고치면 마스크 값과 어긋납니다. 실제 값은 마스크에서 새로 풀어 돌려줍니다.
                string value = Unmask(masked, true, key);
                ReportTampered(value, decoy);
                return value;
            }

            //== 쓸 때 만들어 둔 사본이 마스크와 맞으면 그대로 돌려줍니다. 미끼와 다른 인스턴스라 미끼를 고쳐도 이미 내준 참조는 바뀌지 않습니다.
            //== 사본이 없거나(역직렬화, default) 마스크와 다르면(에디터에서 값을 고친 직후 등) 예전처럼 새로 풀어 만듭니다.
            string plain = _plain;
            if (plain != null && plain.Length == length && MatchesMasked(masked, key, plain))
            {
                return plain;
            }

            return Unmask(masked, true, key);
        }

        //== 평문은 신고로 새지 않도록 길이만 남깁니다. 이미 감지했으면 설명 문자열도 만들지 않습니다.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReportTampered(string value, string decoy)
        {
            if (TamperDetector.IsDetected)
            {
                return;
            }

            TamperDetector.Report(nameof(ProtectedString), DescribeLength(value), DescribeLength(decoy));
        }

        private static bool MatchesMasked(int[] masked, long key, string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if ((char)((masked[i] ^ CharKey(key, i)) & 0xFFFF) != text[i])
                {
                    return false;
                }
            }

            return true;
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
