using System;

namespace Cocoa.Lib.Patch
{
    /// <summary>PatchClient 설정입니다.</summary>
    public sealed class PatchClientOptions
    {
        /// <summary>매니페스트가 있는 폴더 주소(끝의 '/' 는 있어도 없어도 됨). 항목의 상대 url 도 이 기준입니다. 로컬 폴더 전송이면 폴더 경로.</summary>
        public string BaseUrl;

        /// <summary>받아들일 채널. 매니페스트의 channel 과 같아야 합니다.</summary>
        public string Channel = "live";

        /// <summary>전송. 비우면 UnityWebRequestPatchTransport.</summary>
        public IPatchTransport Transport;

        /// <summary>공개키 목록. 비우면 PatchKeyRing.Default.</summary>
        public IPatchKeyResolver Keys;

        /// <summary>지금 UTC 시각. 비우면 DateTime.UtcNow. 서버 시각을 아는 게임은 그 값을 주세요(기기 시계를 되돌려 만료를 피하는 것을 막음).</summary>
        public Func<DateTime> UtcNow;

        /// <summary>지금 앱 버전. 비우면 Application.version.</summary>
        public string AppVersion;

        /// <summary>
        /// 지금 앱 식별자. 비우면 Application.identifier. 매니페스트의 appId 가 이 값과 같아야 받아들입니다(같은 키·채널을 쓰는 다른 앱의 매니페스트 재사용 방지).
        /// 바꾸면 PatchBootOptions.AppId 도 같은 값으로 두세요. 플랫폼마다 식별자가 다르면 공용 AppId 를 정해 쓰거나 플랫폼별 채널을 쓰세요.
        /// </summary>
        public string AppId;

        /// <summary>지금 코드 빌드 ID. 비우면 PatchBuildInfo.CodeBuildId(핫픽스 모듈이 부팅 때 채움).</summary>
        public string LocalBuildId;

        /// <summary>
        /// 캐시 루트. 비우면 persistentDataPath/cocoalib-patch(권장). 바꾸면 이 클라이언트의 슬롯과 sequence 는 그 폴더에 남지만,
        /// 부팅 때 킬 스위치·원격 설정·코드 핫픽스가 읽는 기본 루트와 달라지므로 테스트나 여러 채널을 따로 둘 때만 쓰세요(그때는 PatchBootOptions.CacheRoot 도 같은 값으로, Keys·Channel 도 PatchBootOptions 와 맞추세요).
        /// </summary>
        public string CacheRoot;

        /// <summary>
        /// 받기 정체 시간(초, 기본 30). 받은 바이트가 이 시간 동안 늘지 않으면(연결이 안 되거나 멈춤) 그 파일 받기를 멈추고 실패로 봅니다.
        /// 요청 전체 시간 제한이 아니므로 느린 회선에서 큰 파일도 진행되는 동안은 끝까지 받습니다.
        /// </summary>
        public int StallTimeoutSeconds = 30;

        /// <summary>매니페스트 크기 상한(바이트, 기본 256KB). 넘으면 받다가 멈추고 TooLarge.</summary>
        public long MaxManifestBytes = 256 * 1024;

        /// <summary>서명 파일 크기 상한(바이트, 기본·최대 4KB = PatchFiles.MaxSignatureBytes — 캐시 묶음 파일과 같은 값). RSA-3072 서명은 384 바이트입니다.</summary>
        public long MaxSignatureBytes = PatchFiles.MaxSignatureBytes;

        /// <summary>항목 하나의 크기 상한(바이트, 기본 64MB). handler 의 상한(CheckEntry)과 둘 다 지켜야 받습니다.</summary>
        public long MaxEntryBytes = 64L * 1024 * 1024;

#if UNITY_EDITOR
        /// <summary>에디터 전용: 서명 확인을 건너뜁니다. 빌드에는 이 필드가 없습니다.</summary>
        public bool SkipSignatureInEditor;
#endif
    }

    /// <summary>
    /// 지금 앱의 코드 빌드 정보입니다. 핫픽스 모듈이 부팅 때 주입된 빌드 ID 를 채웁니다. 핫픽스를 쓰지 않으면 비어 있습니다.
    /// </summary>
    public static class PatchBuildInfo
    {
        /// <summary>주입기가 넣은 빌드 ID. 없으면 빈 문자열.</summary>
        public static string CodeBuildId { get; internal set; } = string.Empty;
    }
}
