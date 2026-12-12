using System;
using System.Security.Cryptography;
using System.Text;

namespace Cocoa.Lib.Security
{
    /// <summary>
    /// 바이트를 암호화하고, 고쳐졌는지 확인할 수 있는 인증 태그를 붙입니다. AES-256-CBC 로 암호화한 뒤 HMAC-SHA256 으로 서명합니다(encrypt-then-MAC).
    /// </summary>
    /// <remarks>
    /// 암호화만으로는 고쳐진 것을 알 수 없습니다. 암호문의 바이트를 바꾸면 풀린 평문도 조용히 바뀌고, 운이 나쁘면 오류 없이 엉뚱한 값으로 읽힙니다.
    /// 그래서 암호문 전체에 서명을 붙이고, 풀기 전에 서명부터 확인해 한 바이트라도 바뀌었으면 거부합니다.
    /// <para>
    /// 형식: 표식(4) + IV(16) + 암호문(16의 배수) + 태그(32). IV 는 매번 새로 뽑아 같은 내용도 매번 다른 바이트가 됩니다.
    /// 마스터 키 하나에서 암호화 키와 서명 키를 따로 만들어 씁니다. 같은 키를 두 용도로 쓰지 않기 위해서입니다.
    /// associatedData 는 암호화하지 않지만 서명에 포함되는 값입니다. 세이브 키 이름을 넣으면 다른 키의 파일을 바꿔치기한 것도 거부됩니다.
    /// </para>
    /// <para>
    /// 클라이언트에 들어 있는 키는 결국 꺼낼 수 있습니다. 이 클래스는 파일을 손으로 고치거나 다른 계정의 파일을 옮겨 오는 것을 막는 장치이고, 중요한 값은 서버에서 다시 검증해야 합니다.
    /// 여러 스레드에서 함께 써도 됩니다. 호출마다 만들던 AES 와 HMAC 객체를 인스턴스에 한 벌 두고 잠금으로 나눠 쓰므로, 같은 인스턴스의 호출은 한 번에 하나씩 처리됩니다.
    /// </para>
    /// </remarks>
    public sealed class AuthenticatedCipher
    {
        #region Constants

        private const int IvSize = 16;
        private const int BlockSize = 16;
        private const int TagSize = 32;
        private const int MinMasterKeySize = 16;

        private static readonly byte[] Magic = { (byte)'C', (byte)'L', (byte)'A', 1 };
        private static readonly byte[] EncryptionLabel = Encoding.UTF8.GetBytes("Cocoa.Lib.AuthenticatedCipher.enc.v1");
        private static readonly byte[] MacLabel = Encoding.UTF8.GetBytes("Cocoa.Lib.AuthenticatedCipher.mac.v1");
        private static readonly byte[] Empty = new byte[0];

        #endregion

        #region Fields

        private readonly byte[] _encryptionKey;
        private readonly byte[] _macKey;

        //== Aes.Create 는 이름으로 구현을 찾고 HMAC 은 생성할 때 키 패드를 다시 만들어, 호출마다 만들면 저장마다 할당과 조회 비용이 듭니다.
        //== 한 벌만 만들어 두고 잠금 안에서만 씁니다. 두 객체 모두 스레드에 안전하지 않습니다.
        private readonly object _gate = new object();
        private readonly byte[] _lengthBuffer = new byte[4];
        private Aes _aes;
        private HMACSHA256 _hmac;

        #endregion

        #region Constructors

        /// <param name="masterKey">16바이트 이상의 마스터 키. 32바이트를 권장합니다. 넘긴 배열은 복사하지 않고 파생 키만 만듭니다.</param>
        public AuthenticatedCipher(byte[] masterKey)
        {
            if (masterKey == null)
            {
                throw new ArgumentNullException(nameof(masterKey));
            }

            if (masterKey.Length < MinMasterKeySize)
            {
                throw new ArgumentException($"마스터 키는 {MinMasterKeySize}바이트 이상이어야 합니다.", nameof(masterKey));
            }

            _encryptionKey = DeriveKey(masterKey, EncryptionLabel);
            _macKey = DeriveKey(masterKey, MacLabel);
        }

        #endregion

        #region Public API

        /// <summary>암호화하고 태그를 붙인 바이트를 돌려줍니다.</summary>
        /// <param name="plain">평문. 빈 배열도 됩니다.</param>
        /// <param name="associatedData">암호화하지 않지만 서명에 넣을 값. 풀 때 같은 값을 넘겨야 합니다.</param>
        public byte[] Encrypt(byte[] plain, byte[] associatedData = null)
        {
            if (plain == null)
            {
                throw new ArgumentNullException(nameof(plain));
            }

            byte[] cipher;
            byte[] iv;
            lock (_gate)
            {
                Aes aes = GetAes();
                aes.GenerateIV();
                iv = aes.IV;
                using (ICryptoTransform encryptor = aes.CreateEncryptor())
                {
                    cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
                }
            }

            byte[] result = new byte[Magic.Length + IvSize + cipher.Length + TagSize];
            Buffer.BlockCopy(Magic, 0, result, 0, Magic.Length);
            Buffer.BlockCopy(iv, 0, result, Magic.Length, IvSize);
            Buffer.BlockCopy(cipher, 0, result, Magic.Length + IvSize, cipher.Length);

            int signedLength = result.Length - TagSize;
            byte[] tag = ComputeTag(result, signedLength, associatedData ?? Empty);
            Buffer.BlockCopy(tag, 0, result, signedLength, TagSize);
            return result;
        }

        /// <summary>태그를 확인한 뒤 풉니다. 형식이 다르거나, 한 바이트라도 바뀌었거나, 키나 associatedData 가 다르면 false 입니다.</summary>
        public bool TryDecrypt(byte[] sealedData, out byte[] plain, byte[] associatedData = null)
        {
            plain = null;
            if (!HasValidLayout(sealedData))
            {
                return false;
            }

            //== 서명부터 확인해, 고쳐진 암호문은 풀어 보지도 않습니다.
            int signedLength = sealedData.Length - TagSize;
            byte[] expected = ComputeTag(sealedData, signedLength, associatedData ?? Empty);
            if (!FixedTimeEquals(expected, sealedData, signedLength))
            {
                return false;
            }

            try
            {
                lock (_gate)
                {
                    Aes aes = GetAes();
                    byte[] iv = new byte[IvSize];
                    Buffer.BlockCopy(sealedData, Magic.Length, iv, 0, IvSize);
                    aes.IV = iv;

                    using (ICryptoTransform decryptor = aes.CreateDecryptor())
                    {
                        int cipherStart = Magic.Length + IvSize;
                        plain = decryptor.TransformFinalBlock(sealedData, cipherStart, signedLength - cipherStart);
                    }
                }

                return true;
            }
            catch (CryptographicException)
            {
                //== 서명이 맞으면 일어나지 않지만, 키를 잘못 다룬 구현 실수에 대비합니다.
                plain = null;
                return false;
            }
        }

        /// <summary>이 클래스가 만든 형식처럼 보이는지 앞머리만 확인합니다. 진짜인지는 TryDecrypt 로 확인하세요.</summary>
        public static bool LooksSealed(byte[] data)
        {
            return HasValidLayout(data);
        }

        #endregion

        #region Private Helpers

        //== _gate 안에서만 부릅니다. IV 는 호출마다 정하므로 키와 모드만 한 번 맞춰 둡니다.
        private Aes GetAes()
        {
            if (_aes != null)
            {
                return _aes;
            }

            //== IL2CPP 코드 제거 수준이 높으면 Aes.Create 가 이름으로 찾는 구현이 지워져 null 을 돌려줄 수 있어 직접 만든 구현으로 대신합니다.
            Aes aes = Aes.Create() ?? new AesManaged();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = _encryptionKey;
            _aes = aes;
            return aes;
        }

        //== 서명 대상: associatedData 길이(4) + associatedData + 표식 + IV + 암호문. 길이를 앞에 넣어 경계를 옮겨 붙이는 위조를 막습니다.
        private byte[] ComputeTag(byte[] buffer, int signedLength, byte[] associatedData)
        {
            lock (_gate)
            {
                if (_hmac == null)
                {
                    _hmac = new HMACSHA256(_macKey);
                }

                //== 앞선 호출이 예외로 중간에 끊겼어도 남은 상태 없이 새로 시작합니다.
                HMACSHA256 hmac = _hmac;
                hmac.Initialize();

                //== 길이는 기기와 상관없이 리틀 엔디언 4바이트로 넣습니다. 기존 형식과 같은 바이트입니다.
                int length = associatedData.Length;
                _lengthBuffer[0] = (byte)length;
                _lengthBuffer[1] = (byte)(length >> 8);
                _lengthBuffer[2] = (byte)(length >> 16);
                _lengthBuffer[3] = (byte)(length >> 24);

                hmac.TransformBlock(_lengthBuffer, 0, _lengthBuffer.Length, null, 0);
                hmac.TransformBlock(associatedData, 0, associatedData.Length, null, 0);
                hmac.TransformFinalBlock(buffer, 0, signedLength);

                //== Hash 는 내부 값의 사본을 돌려주므로 다음 호출이 덮어쓰지 않습니다.
                return hmac.Hash;
            }
        }

        private static bool HasValidLayout(byte[] data)
        {
            if (data == null || data.Length < Magic.Length + IvSize + BlockSize + TagSize)
            {
                return false;
            }

            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i])
                {
                    return false;
                }
            }

            //== 암호문은 블록 크기의 배수여야 합니다.
            return (data.Length - Magic.Length - IvSize - TagSize) % BlockSize == 0;
        }

        //== 비교 시간이 어긋나는 위치에 따라 달라지면, 응답 시간으로 태그를 한 바이트씩 맞혀 가는 공격이 가능해 끝까지 비교합니다.
        private static bool FixedTimeEquals(byte[] expected, byte[] buffer, int offset)
        {
            int diff = 0;
            for (int i = 0; i < TagSize; i++)
            {
                diff |= expected[i] ^ buffer[offset + i];
            }

            return diff == 0;
        }

        private static byte[] DeriveKey(byte[] masterKey, byte[] label)
        {
            using (HMACSHA256 hmac = new HMACSHA256(masterKey))
            {
                return hmac.ComputeHash(label);
            }
        }

        #endregion
    }
}
