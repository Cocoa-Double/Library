using System;

namespace Cocoa.Lib.Save
{
    /// <summary>
    /// UTF-16 문자열을 거치지 않고 UTF-8 바이트로 바로 직렬화할 수 있는 직렬화기의 선택 계약입니다.
    /// </summary>
    /// <remarks>
    /// NetworkClient 처럼 결국 바이트가 필요한 곳은 직렬화기가 이 계약을 구현하면 문자열 사본 없이 씁니다. 구현하지 않아도 Serialize 로 동작합니다.
    /// 돌려받은 구간은 구현의 내부 버퍼일 수 있으므로, 같은 인스턴스의 다음 직렬화 호출 전까지만 유효하다고 보고 필요하면 복사하세요.
    /// </remarks>
    public interface IUtf8SaveSerializer
    {
        /// <summary>값을 UTF-8 JSON 바이트로 씁니다. 같은 인스턴스의 다음 직렬화 호출 전까지만 유효한 구간을 돌려줍니다.</summary>
        ArraySegment<byte> SerializeToUtf8<T>(T value);
    }
}
