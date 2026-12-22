using System;
using System.Security.Cryptography;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// RSA PKCS#1 v1.5 + SHA-256 서명을 확인합니다. 키는 3072 비트 이상만 받습니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 공개키는 모듈러스(n)와 지수(e)를 Base64 로 받습니다. PEM(SubjectPublicKeyInfo)을 읽는 ImportSubjectPublicKeyInfo 는 .NET Standard 2.1 에 있지만
    /// Unity 의 Mono·IL2CPP 클래스 라이브러리에서 구현되지 않은 버전이 있어, 모든 런타임에서 되는 RSAParameters 가져오기를 씁니다.
    /// </para>
    /// <para>
    /// RSA.Create() 는 이름으로 구현을 찾기 때문에 IL2CPP 코드 제거 수준이 높으면 null 이 될 수 있어 RSACryptoServiceProvider 로 대신합니다(AuthenticatedCipher 의 Aes 와 같은 패턴).
    /// PSS 와 ECDSA 는 Unity 런타임별 지원이 고르지 않아 쓰지 않습니다.
    /// RSA 객체는 한 벌만 만들고 잠금 안에서 씁니다. 여러 스레드에서 불러도 됩니다.
    /// </para>
    /// </remarks>
    public sealed class RsaSignatureVerifier : ISignatureVerifier, IDisposable
    {
        #region Constants

        /// <summary>받아들이는 최소 키 길이(비트).</summary>
        public const int MinKeyBits = 3072;

        #endregion

        #region Fields

        private readonly object _gate = new object();
        private readonly RSAParameters _parameters;
        private RSA _rsa;

        #endregion

        #region Properties

        /// <summary>키 길이(비트).</summary>
        public int KeyBits { get; }

        #endregion

        #region Constructors

        /// <param name="modulus">모듈러스 n (빅 엔디언 바이트).</param>
        /// <param name="exponent">공개 지수 e (보통 AQAB = 65537).</param>
        public RsaSignatureVerifier(byte[] modulus, byte[] exponent)
        {
            if (modulus == null || modulus.Length == 0)
            {
                throw new ArgumentException("모듈러스가 비었습니다.", nameof(modulus));
            }

            if (exponent == null || exponent.Length == 0)
            {
                throw new ArgumentException("지수가 비었습니다.", nameof(exponent));
            }

            //== 앞의 0 바이트는 길이에 넣지 않습니다(부호 바이트가 붙은 표현 대비).
            int start = 0;
            while (start < modulus.Length - 1 && modulus[start] == 0)
            {
                start++;
            }

            KeyBits = (modulus.Length - start) * 8;
            if (KeyBits < MinKeyBits)
            {
                throw new ArgumentException($"RSA 키가 {KeyBits} 비트입니다. {MinKeyBits} 비트 이상만 씁니다.", nameof(modulus));
            }

            byte[] trimmed = new byte[modulus.Length - start];
            Buffer.BlockCopy(modulus, start, trimmed, 0, trimmed.Length);
            _parameters = new RSAParameters { Modulus = trimmed, Exponent = (byte[])exponent.Clone() };
        }

        /// <summary>Base64 모듈러스와 지수로 만듭니다.</summary>
        public static RsaSignatureVerifier FromBase64(string modulusBase64, string exponentBase64)
        {
            return new RsaSignatureVerifier(Convert.FromBase64String(modulusBase64 ?? string.Empty), Convert.FromBase64String(exponentBase64 ?? string.Empty));
        }

        #endregion

        #region Public API

        public bool Verify(byte[] data, byte[] signature)
        {
            if (data == null || signature == null || signature.Length == 0)
            {
                return false;
            }

            try
            {
                lock (_gate)
                {
                    RSA rsa = GetRsa();
                    return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch (Exception)
            {
                //== 길이가 다른 서명 등은 구현에 따라 예외를 던집니다. 모두 "맞지 않음" 입니다.
                return false;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _rsa?.Dispose();
                _rsa = null;
            }
        }

        #endregion

        #region Private Helpers

        private RSA GetRsa()
        {
            if (_rsa != null)
            {
                return _rsa;
            }

            RSA rsa = RSA.Create() ?? new RSACryptoServiceProvider();
            rsa.ImportParameters(_parameters);
            _rsa = rsa;
            return rsa;
        }

        #endregion
    }
}
