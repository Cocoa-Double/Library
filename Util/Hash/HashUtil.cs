using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Cocoa.Lib.Util
{
    /// <summary>
    /// 16 진수 변환, SHA-256, HMAC-SHA256, FNV-1a 해시 도우미입니다.
    /// </summary>
    /// <remarks>
    /// FNV-1a 는 지문(캐시 키, 변경 감지)용입니다. 보안 검사에는 SHA-256 을 쓰세요.
    /// <see cref="Fnv1a64(ulong, uint)"/> 처럼 상태를 넘기는 오버로드는 값 하나(32 비트 단어 또는 문자)를 한 번에 섞습니다. 바이트 단위의 표준 FNV-1a 와 결과가 다르니
    /// 기존 지문과 맞춰야 하면 같은 섞기 단위를 쓰세요. 모든 계산은 unchecked 라 프로젝트가 checked 산술이어도 넘침 예외가 나지 않습니다.
    /// </remarks>
    public static class HashUtil
    {
        #region Constants

        /// <summary>FNV-1a 64 비트 초기값.</summary>
        public const ulong Fnv1a64Offset = 14695981039346656037UL;

        /// <summary>FNV-1a 64 비트 소수.</summary>
        public const ulong Fnv1a64Prime = 1099511628211UL;

        /// <summary>FNV-1a 32 비트 초기값.</summary>
        public const uint Fnv1a32Offset = 2166136261U;

        /// <summary>FNV-1a 32 비트 소수.</summary>
        public const uint Fnv1a32Prime = 16777619U;

        #endregion

        #region Static Fields

        private static readonly char[] HexDigits = "0123456789abcdef".ToCharArray();

        #endregion

        #region Public API - Hex

        /// <summary>바이트를 소문자 16 진수로 바꿉니다.</summary>
        public static string ToHex(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            char[] chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = HexDigits[bytes[i] >> 4];
                chars[i * 2 + 1] = HexDigits[bytes[i] & 0xF];
            }

            return new string(chars);
        }

        /// <summary>두 16 진수 해시가 같은지 앞뒤 공백과 대소문자를 무시하고 비교합니다. 하나라도 비었으면 false 입니다.</summary>
        public static bool HexEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }

            return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Public API - SHA-256 / HMAC

        /// <summary>
        /// SHA-256 구현을 만듭니다. IL2CPP 코드 제거 수준이 높으면 SHA256.Create 가 이름으로 찾는 구현이 지워져 null 을 돌려줄 수 있어 직접 만든 구현으로 대신합니다.
        /// </summary>
        public static SHA256 CreateSha256()
        {
            return SHA256.Create() ?? new SHA256Managed();
        }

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

        /// <summary>스트림을 현재 위치부터 끝까지 읽어 SHA-256 을 소문자 16 진수 64 자로 돌려줍니다. 큰 파일을 통째로 메모리에 올리지 않을 때 씁니다.</summary>
        public static string Sha256Hex(Stream stream)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            using (SHA256 sha = CreateSha256())
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        /// <summary>문자열을 UTF-8(BOM 없음)로 바꾼 바이트의 SHA-256 을 소문자 16 진수 64 자로 돌려줍니다.</summary>
        public static string Sha256Hex(string text)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            return Sha256Hex(Encoding.UTF8.GetBytes(text));
        }

        /// <summary>HMAC-SHA256 을 한 번 계산합니다.</summary>
        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            using (HMACSHA256 hmac = new HMACSHA256(key))
            {
                return hmac.ComputeHash(data);
            }
        }

        #endregion

        #region Public API - FNV-1a 64

        /// <summary>값 하나(32 비트 단어)를 섞습니다: (hash ^ value) * prime. 처음에는 hash 로 <see cref="Fnv1a64Offset"/> 을 넘기세요.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Fnv1a64(ulong hash, uint value)
        {
            unchecked
            {
                return (hash ^ value) * Fnv1a64Prime;
            }
        }

        /// <summary>문자열의 문자를 하나씩(UTF-16 단위) 섞습니다. null 은 빈 문자열로 봅니다.</summary>
        public static ulong Fnv1a64(ulong hash, string text)
        {
            if (text == null)
            {
                return hash;
            }

            unchecked
            {
                for (int i = 0; i < text.Length; i++)
                {
                    hash = (hash ^ text[i]) * Fnv1a64Prime;
                }
            }

            return hash;
        }

        /// <summary>바이트 배열의 표준 FNV-1a 64 비트 해시(바이트 단위)를 돌려줍니다.</summary>
        public static ulong Fnv1a64(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            ulong hash = Fnv1a64Offset;
            unchecked
            {
                for (int i = 0; i < data.Length; i++)
                {
                    hash = (hash ^ data[i]) * Fnv1a64Prime;
                }
            }

            return hash;
        }

        #endregion

        #region Public API - FNV-1a 32

        /// <summary>값 하나(32 비트 단어)를 섞습니다: (hash ^ value) * prime. 처음에는 hash 로 <see cref="Fnv1a32Offset"/> 을 넘기세요.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Fnv1a32(uint hash, uint value)
        {
            unchecked
            {
                return (hash ^ value) * Fnv1a32Prime;
            }
        }

        /// <summary>문자열의 문자를 하나씩(UTF-16 단위) 섞습니다. null 은 빈 문자열로 봅니다.</summary>
        public static uint Fnv1a32(uint hash, string text)
        {
            if (text == null)
            {
                return hash;
            }

            unchecked
            {
                for (int i = 0; i < text.Length; i++)
                {
                    hash = (hash ^ text[i]) * Fnv1a32Prime;
                }
            }

            return hash;
        }

        /// <summary>바이트 배열의 표준 FNV-1a 32 비트 해시(바이트 단위)를 돌려줍니다.</summary>
        public static uint Fnv1a32(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            uint hash = Fnv1a32Offset;
            unchecked
            {
                for (int i = 0; i < data.Length; i++)
                {
                    hash = (hash ^ data[i]) * Fnv1a32Prime;
                }
            }

            return hash;
        }

        #endregion
    }
}
