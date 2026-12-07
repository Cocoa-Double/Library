namespace Cocoa.Lib.Save
{
    /// <summary>
    /// 세이브 암호화에 쓸 마스터 키를 공급하는 계약입니다. EncryptedSaveStorage 가 읽고 쓸 때마다 묻습니다.
    /// </summary>
    /// <remarks>
    /// 계정 ID 로 키를 만들면 다른 계정의 세이브 파일을 옮겨 와도 열리지 않습니다. 기본 구현은 <see cref="DerivedSaveKeyProvider"/> 입니다.
    /// 계정 정보가 아직 준비되지 않았다면 false 를 돌려주세요. 틀린 키로 저장하면 나중에 그 계정으로 열 수 없습니다.
    /// </remarks>
    public interface ISaveKeyProvider
    {
        /// <summary>16바이트 이상의 마스터 키를 가져옵니다. 지금 줄 수 없으면 false.</summary>
        bool TryGetKey(out byte[] key);
    }
}
