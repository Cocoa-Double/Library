using System;
using System.Collections.Generic;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 원격 패치 매니페스트(patch-manifest.json)입니다. 서버(정적 CDN)에 올리는 단 하나의 진입 파일이며, 같은 폴더의 patch-manifest.json.sig 가 이 파일 바이트 전체의 서명입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// JsonUtility 로 읽고 쓰는 형식이라 필드 이름이 곧 JSON 키입니다. 사전 대신 배열({key, value})을 쓰는 것도 JsonUtility 가 사전을 직렬화하지 못하기 때문입니다.
    /// 날짜는 "2026-12-22T00:00:00Z" 처럼 UTC ISO 8601 문자열입니다. 숫자 타임스탬프보다 사람이 읽고 고치기 쉽고, 파싱은 InvariantCulture 로 합니다.
    /// </para>
    /// <para>
    /// 검증 순서는 PatchManifestValidator 를 보세요(서명 → 스키마·채널·appId → 만료 → sequence → appVersion·buildId → 항목 → 파일별 sha256).
    /// 서명이 확인되기 전에는 keyId 하나만 읽고, 나머지 값은 서명이 맞은 뒤에만 해석합니다.
    /// </para>
    /// </remarks>
    [Serializable]
    public sealed class PatchManifest
    {
        #region Constants

        /// <summary>지금 라이브러리가 읽는 스키마 번호입니다. 다르면 거부합니다.</summary>
        public const int CurrentSchema = 1;

        /// <summary>매니페스트 파일 이름.</summary>
        public const string FileName = "patch-manifest.json";

        /// <summary>서명 파일 이름. 내용은 RSA 서명 원시 바이트(3072 비트 키면 384 바이트)입니다.</summary>
        public const string SignatureFileName = "patch-manifest.json.sig";

        #endregion

        #region Fields

        /// <summary>형식 번호. <see cref="CurrentSchema"/> 와 같아야 합니다.</summary>
        public int schema = CurrentSchema;

        /// <summary>배포 채널(live, qa 등). 클라이언트 옵션의 채널과 같아야 합니다. 다른 채널의 매니페스트를 끼워 넣는 공격을 막습니다.</summary>
        public string channel;

        /// <summary>
        /// 대상 앱 식별자(Application.identifier, 예 com.company.game). 필수이며 클라이언트 옵션의 AppId 와 같아야 합니다.
        /// 같은 서명 키·채널을 쓰는 다른 게임의 매니페스트를 이 앱에 끼워 넣는 것을 막습니다(앱마다 키를 따로 두는 것을 권장).
        /// </summary>
        public string appId;

        /// <summary>
        /// 단조 증가 번호. 마지막으로 받아들인 값보다 작으면 거부해, 옛 매니페스트를 다시 보내 되돌리는 공격(재전송)을 막습니다.
        /// 같은 값은 마지막으로 받아들인 매니페스트와 바이트가 똑같을 때만 다시 받습니다(같은 번호로 다른 내용을 서명한 경우 옛 것으로 되돌리지 못하게).
        /// </summary>
        public long sequence;

        /// <summary>발행 시각(UTC ISO 8601). 정보용입니다.</summary>
        public string issuedAt;

        /// <summary>만료 시각(UTC ISO 8601). 필수입니다. 지나면 거부합니다. 유출된 옛 매니페스트가 영원히 쓰이지 않게 합니다.</summary>
        public string expiresAt;

        /// <summary>대상 앱 버전(Application.version). 비우면 모든 버전, 값이 있으면 같은 버전에서만 받아들입니다.</summary>
        public string appVersion;

        /// <summary>대상 코드 빌드 ID(핫픽스 주입기가 만든 값). 비우면 확인하지 않습니다.</summary>
        public string buildId;

        /// <summary>서명한 공개키의 ID. 클라이언트의 신뢰 저장소(PatchTrustStore)에서 이 ID 로 공개키를 찾습니다.</summary>
        public string keyId;

        /// <summary>원격 킬 스위치. 원격에서는 끄기만 할 수 있습니다.</summary>
        public PatchKillSwitchData killSwitch = new PatchKillSwitchData();

        /// <summary>매니페스트 안에 바로 담는 작은 원격 설정 값. 큰 설정은 kind=config 항목(파일)으로 보냅니다.</summary>
        public List<PatchConfigItem> config = new List<PatchConfigItem>();

        /// <summary>내려받을 파일 목록.</summary>
        public List<PatchEntry> entries = new List<PatchEntry>();

        #endregion
    }

    /// <summary>매니페스트의 파일 항목 하나입니다.</summary>
    [Serializable]
    public sealed class PatchEntry
    {
        /// <summary>종류. <see cref="PatchKind"/> 의 값(code, catalog, table, config) 또는 직접 만든 handler 의 종류 이름.</summary>
        public string kind;

        /// <summary>같은 종류 안에서의 이름. 캐시 슬롯의 파일 이름이 되므로 영문, 숫자, '-', '_', '.' 만 씁니다.</summary>
        public string id;

        /// <summary>파일 위치. 절대 URL 이거나 매니페스트 위치 기준 상대 경로입니다.</summary>
        public string url;

        /// <summary>파일 바이트의 SHA-256(소문자 16 진수 64 자).</summary>
        public string sha256;

        /// <summary>파일 크기(바이트). 중단된 다운로드를 해시 계산 전에 걸러 냅니다.</summary>
        public long size;

        /// <summary>code 항목의 대상 빌드 ID. 지금 앱의 빌드 ID 와 다르면 이 항목을 건너뜁니다.</summary>
        public string buildId;

        /// <summary>이 항목을 받을 최소 앱 버전. 비우면 제한 없음.</summary>
        public string minAppVersion;
    }

    /// <summary>
    /// 원격 킬 스위치 값입니다. 모든 값이 "끄기" 방향이라, 원격에서 켜져 있지 않은 기능을 켤 수는 없습니다.
    /// </summary>
    [Serializable]
    public sealed class PatchKillSwitchData
    {
        /// <summary>true 면 코드 핫픽스를 적용하지 않습니다(다음 실행부터, 이미 올라간 패치는 프로세스가 끝날 때까지 남음).</summary>
        public bool disableCodeHotfix;

        /// <summary>true 면 데이터 패치(catalog, table, config 항목)를 새로 적용하지 않습니다.</summary>
        public bool disableDataPatch;

        /// <summary>게임이 정한 기능 이름 목록. PatchKillSwitch.IsFeatureEnabled 가 false 를 돌려줍니다.</summary>
        public List<string> disabledFeatures = new List<string>();
    }

    /// <summary>원격 설정 키-값 한 쌍입니다. 값은 문자열이며 RemoteConfig 가 int, float, bool 로 바꿔 읽습니다.</summary>
    [Serializable]
    public sealed class PatchConfigItem
    {
        public string key;
        public string value;

        public PatchConfigItem()
        {
        }

        public PatchConfigItem(string key, string value)
        {
            this.key = key;
            this.value = value;
        }
    }

    /// <summary>kind=config 항목 파일의 내용입니다. {"items":[{"key":"..","value":".."}]}</summary>
    [Serializable]
    public sealed class PatchConfigFile
    {
        public List<PatchConfigItem> items = new List<PatchConfigItem>();
    }

    /// <summary>기본 제공 항목 종류 이름입니다.</summary>
    public static class PatchKind
    {
        /// <summary>코드 핫픽스 DLL(CocoaLib.Hotfix).</summary>
        public const string Code = "code";

        /// <summary>Addressables 원격 카탈로그(CocoaLib.Patch.Addressables).</summary>
        public const string Catalog = "catalog";

        /// <summary>마스터 테이블 JSON(MasterTablePatchHandler).</summary>
        public const string Table = "table";

        /// <summary>원격 설정 파일(RemoteConfigPatchHandler).</summary>
        public const string Config = "config";
    }
}
