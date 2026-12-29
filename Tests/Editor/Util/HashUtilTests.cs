using System.IO;
using System.Text;
using NUnit.Framework;

using Cocoa.Lib.Util;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>HashUtil 을 알려진 값과, 기존 FNV 구현(스프라이트 굽기, 테이블 키 지문)과 비트 단위로 맞춰 봅니다.</summary>
    public sealed class HashUtilTests
    {
        #region Tests

        [Test]
        public void ToHex_LowercaseAndHexEquals()
        {
            Assert.AreEqual("00ff10ab", HashUtil.ToHex(new byte[] { 0x00, 0xFF, 0x10, 0xAB }));
            Assert.AreEqual(string.Empty, HashUtil.ToHex(new byte[0]));
            Assert.IsTrue(HashUtil.HexEquals(" AbC ", "abc"));
            Assert.IsFalse(HashUtil.HexEquals("abc", null));
            Assert.IsFalse(HashUtil.HexEquals(string.Empty, string.Empty));
        }

        [Test]
        public void Sha256_KnownVectors()
        {
            const string abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
            Assert.AreEqual(abc, HashUtil.Sha256Hex(Encoding.ASCII.GetBytes("abc")));
            Assert.AreEqual(abc, HashUtil.Sha256Hex("abc"));
            using (MemoryStream stream = new MemoryStream(Encoding.ASCII.GetBytes("abc")))
            {
                Assert.AreEqual(abc, HashUtil.Sha256Hex(stream));
            }

            Assert.AreEqual("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", HashUtil.Sha256Hex(new byte[0]));
        }

        [Test]
        public void HmacSha256_Rfc4231Case2()
        {
            byte[] mac = HashUtil.HmacSha256(Encoding.ASCII.GetBytes("Jefe"), Encoding.ASCII.GetBytes("what do ya want for nothing?"));
            Assert.AreEqual("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", HashUtil.ToHex(mac));
        }

        [Test]
        public void Fnv1a_StandardByteVectors()
        {
            Assert.AreEqual(0xcbf29ce484222325UL, HashUtil.Fnv1a64(new byte[0]));
            Assert.AreEqual(0xaf63dc4c8601ec8cUL, HashUtil.Fnv1a64(Encoding.ASCII.GetBytes("a")));
            Assert.AreEqual(0x85944171f73967e8UL, HashUtil.Fnv1a64(Encoding.ASCII.GetBytes("foobar")));
            Assert.AreEqual(0x811c9dc5U, HashUtil.Fnv1a32(new byte[0]));
            Assert.AreEqual(0xe40c292cU, HashUtil.Fnv1a32(Encoding.ASCII.GetBytes("a")));
            Assert.AreEqual(0xbf9cf968U, HashUtil.Fnv1a32(Encoding.ASCII.GetBytes("foobar")));

            //== ASCII 문자열은 문자 단위와 바이트 단위 결과가 같습니다.
            Assert.AreEqual(0x85944171f73967e8UL, HashUtil.Fnv1a64(HashUtil.Fnv1a64Offset, "foobar"));
            Assert.AreEqual(0xbf9cf968U, HashUtil.Fnv1a32(HashUtil.Fnv1a32Offset, "foobar"));
        }

        [Test]
        public void Fnv1a64_WordMix_MatchesSpriteBakerAlgorithm()
        {
            uint[] words = { 64u, 32u, 0x3f000000u, 0xbf800000u, 0xff00ff00u, 0x12345678u, uint.MaxValue };

            ulong expected = 14695981039346656037UL;
            for (int i = 0; i < words.Length; i++)
            {
                unchecked
                {
                    expected ^= words[i];
                    expected *= 1099511628211UL;
                }
            }

            ulong actual = HashUtil.Fnv1a64Offset;
            for (int i = 0; i < words.Length; i++)
            {
                actual = HashUtil.Fnv1a64(actual, words[i]);
            }

            Assert.AreEqual(expected, actual);
        }

        [Test]
        public void Fnv1a64_CharMix_MatchesTableKeyMarker()
        {
            string[] keys = { "Sword", "Shield", string.Empty, "포션" };

            ulong expected = 14695981039346656037UL;
            for (int i = 0; i < keys.Length; i++)
            {
                unchecked
                {
                    for (int c = 0; c < keys[i].Length; c++)
                    {
                        expected = (expected ^ keys[i][c]) * 1099511628211UL;
                    }

                    expected = (expected ^ '\n') * 1099511628211UL;
                }
            }

            ulong actual = HashUtil.Fnv1a64Offset;
            for (int i = 0; i < keys.Length; i++)
            {
                actual = HashUtil.Fnv1a64(actual, keys[i]);
                actual = HashUtil.Fnv1a64(actual, '\n');
            }

            Assert.AreEqual(expected, actual);
        }

        #endregion
    }
}
