using System;
using System.Security.Cryptography;

namespace Cocoa.Lib.Patch
{
    /// <summary>SHA-256 과 16 진수 변환 도우미입니다.</summary>
    public static class PatchHash
    {
        #region Static Fields

        private static readonly char[] HexDigits = "0123456789abcdef".ToCharArray();

        #endregion

        #region Public API

        /// <summary>바이트의 SHA-256 을 소문자 16 진수 64 자로 돌려줍니다.</summary>
        public static string Sha256Hex(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            using (SHA256 sha = CreateSha256())
            {
                return ToHex(sha.ComputeHash(data));
            }
        }

        /// <summary>바이트를 소문자 16 진수로 바꿉니다.</summary>
        public static string ToHex(byte[] bytes)
        {
            char[] chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = HexDigits[bytes[i] >> 4];
                chars[i * 2 + 1] = HexDigits[bytes[i] & 0xF];
            }

            return new string(chars);
        }

        /// <summary>두 16 진수 해시가 같은지 대소문자를 무시하고 비교합니다. 하나라도 비었으면 false 입니다.</summary>
        public static bool HexEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }

            return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Internal API

        //== IL2CPP 코드 제거 수준이 높으면 SHA256.Create 가 이름으로 찾는 구현이 지워져 null 을 돌려줄 수 있어 직접 만든 구현으로 대신합니다(AuthenticatedCipher 의 Aes 와 같은 이유).
        internal static SHA256 CreateSha256()
        {
            return SHA256.Create() ?? new SHA256Managed();
        }

        #endregion
    }
}
