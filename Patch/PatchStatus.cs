namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 패치 확인·검증·적용의 결과 상태입니다. 실패는 예외가 아니라 이 값으로 돌려줍니다(라이브러리의 Save, Network 와 같은 원칙).
    /// </summary>
    public enum PatchStatus
    {
        /// <summary>성공.</summary>
        Ok = 0,

        /// <summary>새로 적용할 것이 없습니다(같은 sequence, 같은 파일).</summary>
        UpToDate,

        /// <summary>매니페스트나 서명 파일을 받지 못했습니다(오프라인, 404, 타임아웃).</summary>
        DownloadFailed,

        /// <summary>JSON 형식이 깨졌거나 필수 값이 없습니다.</summary>
        InvalidFormat,

        /// <summary>keyId 에 해당하는 신뢰 공개키가 없습니다.</summary>
        UnknownKey,

        /// <summary>릴리스 빌드에서 dev- 로 시작하는 개발용 키로 서명된 매니페스트를 거부했습니다.</summary>
        DevKeyRejected,

        /// <summary>서명이 맞지 않습니다(바이트 변조, 다른 키).</summary>
        BadSignature,

        /// <summary>스키마 번호가 다릅니다.</summary>
        SchemaMismatch,

        /// <summary>채널이 다릅니다.</summary>
        ChannelMismatch,

        /// <summary>만료됐거나 만료 시각이 없습니다.</summary>
        Expired,

        /// <summary>마지막으로 받아들인 sequence 보다 작습니다(옛 매니페스트 재전송).</summary>
        OldSequence,

        /// <summary>매니페스트의 대상 앱 버전이 지금 앱과 다릅니다.</summary>
        AppVersionMismatch,

        /// <summary>대상 코드 빌드 ID 가 지금 앱과 다릅니다.</summary>
        BuildIdMismatch,

        /// <summary>파일 크기가 다릅니다(중단된 다운로드 포함).</summary>
        SizeMismatch,

        /// <summary>파일 SHA-256 이 다릅니다.</summary>
        HashMismatch,

        /// <summary>크기 상한(매니페스트 256KB, 서명 4KB, 항목은 handler·옵션 상한)을 넘어 받지 않았습니다.</summary>
        TooLarge,

        /// <summary>항목 종류를 처리할 handler 가 등록되지 않았습니다.</summary>
        NoHandler,

        /// <summary>handler 가 내용을 거부했거나 적용에 실패했습니다.</summary>
        HandlerFailed,

        /// <summary>킬 스위치나 설정으로 꺼져 있습니다.</summary>
        Disabled,

        /// <summary>디스크 쓰기, 폴더 교체에 실패했습니다.</summary>
        StorageFailed,

        /// <summary>취소됐습니다.</summary>
        Canceled,

        /// <summary>매니페스트의 appId 가 없거나 지금 앱(PatchClientOptions.AppId)과 다릅니다.</summary>
        AppIdMismatch
    }
}
