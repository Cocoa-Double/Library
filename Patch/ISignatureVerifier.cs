namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 서명 하나를 확인하는 계약입니다. 기본 구현은 RSA PKCS#1 v1.5 + SHA-256 의 <see cref="RsaSignatureVerifier"/> 입니다.
    /// </summary>
    /// <remarks>
    /// 클라이언트에는 공개키만 들어갑니다. 공개키로는 서명을 만들 수 없으므로, 앱을 뜯어 봐도 가짜 패치를 만들 수 없습니다.
    /// 그래서 대칭키 HMAC(키 하나로 서명과 확인을 모두 하는 방식)은 서명에 쓰지 않습니다. 앱에서 키를 꺼내면 누구나 서명할 수 있기 때문입니다.
    /// </remarks>
    public interface ISignatureVerifier
    {
        /// <summary>data 전체에 대한 signature 가 맞으면 true. 예외를 던지지 않습니다.</summary>
        bool Verify(byte[] data, byte[] signature);
    }

    /// <summary>keyId 로 서명 확인기를 찾는 계약입니다. 공개키 여러 개를 두고 키를 바꿔 가며 쓸 수 있게 합니다.</summary>
    public interface IPatchKeyResolver
    {
        /// <summary>keyId 의 확인기를 찾습니다. 없으면 false.</summary>
        bool TryGetVerifier(string keyId, out ISignatureVerifier verifier);
    }
}
