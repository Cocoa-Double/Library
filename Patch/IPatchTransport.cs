using System.Threading;
using System.Threading.Tasks;

namespace Cocoa.Lib.Patch
{
    /// <summary>파일 하나를 받아 온 결과입니다.</summary>
    public readonly struct PatchFetchResult
    {
        public PatchFetchResult(bool success, byte[] data, long httpStatusCode, string error, bool tooLarge)
        {
            Success = success;
            Data = data;
            HttpStatusCode = httpStatusCode;
            Error = error;
            TooLarge = tooLarge;
        }

        /// <summary>바이트를 끝까지 받았는지. 내용이 맞는지는 검증기가 따로 봅니다.</summary>
        public bool Success { get; }

        /// <summary>받은 바이트. 실패하면 null. 전송의 내부 버퍼일 수 있으니 고치지 마세요(바꿔야 하면 사본을 만드세요).</summary>
        public byte[] Data { get; }

        /// <summary>HTTP 응답 코드. 파일 전송은 0.</summary>
        public long HttpStatusCode { get; }

        /// <summary>실패 이유.</summary>
        public string Error { get; }

        /// <summary>크기 상한을 넘어 받다가 멈췄는지(또는 받기 전에 거부했는지).</summary>
        public bool TooLarge { get; }

        public static PatchFetchResult Ok(byte[] data, long httpStatusCode = 0)
        {
            return new PatchFetchResult(true, data, httpStatusCode, null, false);
        }

        public static PatchFetchResult Fail(string error, long httpStatusCode = 0)
        {
            return new PatchFetchResult(false, null, httpStatusCode, error, false);
        }

        public static PatchFetchResult Exceeded(long maxBytes)
        {
            return new PatchFetchResult(false, null, 0, $"크기 상한 {maxBytes} 바이트를 넘었습니다.", true);
        }
    }

    /// <summary>
    /// 매니페스트, 서명, 패치 파일을 바이트로 받아 오는 계약입니다. 인증·재시도 같은 정책은 넣지 않고 한 번 받아 오기만 합니다.
    /// </summary>
    /// <remarks>
    /// 기본 구현은 <see cref="UnityWebRequestPatchTransport"/>(HTTP/HTTPS), 로컬 폴더용 <see cref="FolderPatchTransport"/>(테스트·샘플) 입니다.
    /// 라이브러리의 Network 모듈(ITransport)은 응답 본문을 문자열로 다루고 UniTask 가 필요해, DLL 같은 바이너리를 받는 이 계약과 분리했습니다.
    /// <para>
    /// maxBytes 를 넘는 응답은 끝까지 받지 말고 멈춘 뒤 <see cref="PatchFetchResult.Exceeded"/> 로 돌려줘야 합니다. 서버나 중간자가 큰 응답으로 메모리·데이터를 소모시키는 것을 막습니다
    /// (매니페스트 256KB, 서명 4KB, 항목은 매니페스트의 size 와 handler 상한).
    /// </para>
    /// 반환 타입이 Task 인 이유는 UniTask 유무와 상관없이 같은 모양으로 구현하게 하기 위해서이며(UniTask 쪽은 AsTask 로 넘기면 됨),
    /// Unity 의 동기화 문맥 덕분에 await 뒤는 메인 스레드로 돌아옵니다. 취소되면 OperationCanceledException 을 던지고, 그 밖의 실패는 결과로 돌려줘야 합니다.
    /// </remarks>
    public interface IPatchTransport
    {
        /// <summary>
        /// url 의 바이트를 받아 옵니다. maxBytes 를 넘으면 멈추고 TooLarge 결과. stallTimeoutSeconds 는 받은 바이트가 그 시간 동안 늘지 않으면 멈추는 정체 시간입니다(요청 전체 시간 제한이 아님).
        /// </summary>
        Task<PatchFetchResult> FetchAsync(string url, long maxBytes, int stallTimeoutSeconds, CancellationToken cancellationToken);
    }
}
