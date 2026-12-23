using System;
using UnityEngine;

namespace Cocoa.Lib.Patch
{
    /// <summary>
    /// 앱을 켤 때 디스크에 남은 패치(코드 핫픽스, 테이블, 카탈로그, 원격 설정, 킬 스위치)를 다시 검증하는 기준입니다.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 받은 뒤 디스크의 파일이 바뀌었을 수 있으므로(루팅 기기, 다른 앱, 손상), 부팅 경로는 슬롯에 함께 남긴 매니페스트 원본과 서명을 다시 확인하고 그 매니페스트의 해시로 파일을 대조합니다.
    /// 확인 항목: 서명과 dev- 키 규칙, 채널, appId, appVersion(앱을 업데이트하면 옛 버전용 매니페스트는 쓰지 않음), 코드 항목·최상위 buildId 가 지금 앱과 같은지,
    /// 만료(expiresAt + <see cref="ExpiryGraceDays"/> 일까지 유예), sequence 가 state.json 의 마지막 값보다 작지 않은지(옛 슬롯으로 되돌리기 방지).
    /// 항목마다 최소 앱 버전(minAppVersion)과 buildId 도 확인 때와 같은 규칙(PatchManifestValidator.CheckEntry)으로 다시 보고, 맞지 않는 항목은 올리지 않습니다.
    /// </para>
    /// <para>
    /// 만료 유예를 두는 이유: 오프라인으로 며칠 켜도 이미 받은 버그 수정·설정이 바로 사라지지 않게 하면서, 유출된 옛 매니페스트가 영원히 쓰이지는 않게 하기 위해서입니다.
    /// 확인할 때마다 PatchClient 가 슬롯의 매니페스트를 최신으로 바꿔 두므로(바뀐 파일이 없어도), 정상적으로 확인하는 앱은 만료에 걸리지 않습니다.
    /// 값을 바꾸려면 첫 씬보다 먼저(RuntimeInitializeOnLoadMethod SubsystemRegistration 또는 AfterAssembliesLoaded) 바꾸세요. 코드 핫픽스가 BeforeSceneLoad 에 읽습니다.
    /// </para>
    /// </remarks>
    public static class PatchBootOptions
    {
        private static string _appVersion;
        private static string _appId;
        private static bool _warnedEmptyAppId;

        /// <summary>받아들일 채널. PatchClientOptions.Channel 과 같아야 합니다(기본 "live").</summary>
        public static string Channel { get; set; } = "live";

        /// <summary>공개키 목록. 비우면 PatchKeyRing.Default.</summary>
        public static IPatchKeyResolver Keys { get; set; }

        /// <summary>만료 뒤 부팅 때 더 받아들이는 일수(기본 30). 0 이면 만료 즉시 쓰지 않습니다.</summary>
        public static int ExpiryGraceDays { get; set; } = 30;

        /// <summary>캐시 루트. 비우면 persistentDataPath/cocoalib-patch.</summary>
        public static string CacheRoot { get; set; }

        /// <summary>지금 UTC 시각. 비우면 DateTime.UtcNow.</summary>
        public static Func<DateTime> UtcNow { get; set; }

        /// <summary>지금 앱 버전. 비우면 Application.version. PatchClientOptions.AppVersion 과 같아야 합니다.</summary>
        public static string AppVersion { get; set; }

        /// <summary>
        /// 지금 앱 식별자. 비우면 Application.identifier. PatchClientOptions.AppId 와 같아야 합니다.
        /// 플랫폼마다 식별자가 다르면(iOS 번들 ID 와 Android 패키지 이름이 다름) 공용 AppId 를 정해 매니페스트와 두 옵션에 같이 쓰거나, 플랫폼별 채널을 쓰세요.
        /// 이 값은 부팅 재검증(코드 핫픽스는 BeforeSceneLoad)보다 먼저 정해야 하므로 RuntimeInitializeOnLoadMethod(AfterAssembliesLoaded)에서 정하세요.
        /// </summary>
        public static string AppId { get; set; }

        internal static IPatchKeyResolver ResolveKeys()
        {
            return Keys ?? PatchKeyRing.Default;
        }

        //== 부팅 재검증에 쓸 키 목록을 다 읽었는지. 기본 키 목록(Resources)을 아직 읽지 못했으면 false — 이때의 서명 확인 실패를 "슬롯 없음"으로 저장하지 않게 합니다.
        internal static bool KeysReady()
        {
            if (Keys != null)
            {
                return true;
            }

            PatchKeyRing ring = PatchKeyRing.Default;
            return ring != null && PatchKeyRing.IsDefaultStoreLoaded;
        }

        internal static string ResolveRoot()
        {
            return string.IsNullOrEmpty(CacheRoot) ? PatchFiles.DefaultRoot : CacheRoot;
        }

        internal static DateTime ResolveNow()
        {
            return UtcNow != null ? UtcNow() : DateTime.UtcNow;
        }

        internal static string ResolveAppVersion()
        {
            return string.IsNullOrEmpty(AppVersion) ? DefaultAppVersion : AppVersion;
        }

        internal static string ResolveAppId()
        {
            string id = string.IsNullOrEmpty(AppId) ? DefaultAppId : AppId;
            WarnIfEmptyAppId(id);
            return id;
        }

        /// <summary>
        /// Application.version. Unity API 는 메인 스레드에서만 읽을 수 있어, 메인 스레드에서 처음 읽은 값을 저장해 두고 그 뒤로는 저장한 값을 씁니다
        /// (부팅 SubsystemRegistration 에서 비운 뒤 미리 읽어 둠). 다른 스레드에서 처음 읽으면 예외가 나고 저장하지 않습니다.
        /// </summary>
        internal static string DefaultAppVersion
        {
            get
            {
                if (_appVersion == null)
                {
                    _appVersion = Application.version ?? string.Empty;
                }

                return _appVersion;
            }
        }

        /// <summary><see cref="PlatformDefaultAppId"/>. <see cref="DefaultAppVersion"/> 와 같이 처음 읽은 값을 저장합니다.</summary>
        internal static string DefaultAppId
        {
            get
            {
                if (_appId == null)
                {
                    _appId = PlatformDefaultAppId;
                }

                return _appId;
            }
        }

        /// <summary>
        /// AppId 를 따로 정하지 않았을 때 쓰는 앱 식별자입니다. Application.identifier 를 쓰되, 그 값이 비는 플랫폼(Windows·Linux 플레이어)에서는 "회사 이름.제품 이름" 입니다.
        /// </summary>
        /// <remarks>
        /// 에디터의 Application.identifier 는 Player Settings 의 값을 돌려주지만 Windows·Linux 플레이어는 빈 문자열을 돌려줍니다. 에디터에서 게시한 매니페스트를
        /// 그 플레이어가 받을 수 있도록, 에디터에서도 활성 빌드 대상이 Windows·Linux 면 플레이어와 같은 값을 돌려줍니다. 게시 도구(개발용 기본값)도 이 값을 씁니다.
        /// 메인 스레드에서만 읽습니다.
        /// </remarks>
        public static string PlatformDefaultAppId
        {
            get
            {
                string id = Application.identifier;
#if UNITY_EDITOR
                UnityEditor.BuildTarget target = UnityEditor.EditorUserBuildSettings.activeBuildTarget;
                if (target == UnityEditor.BuildTarget.StandaloneWindows || target == UnityEditor.BuildTarget.StandaloneWindows64 || target == UnityEditor.BuildTarget.StandaloneLinux64)
                {
                    id = null;
                }
#endif
                if (string.IsNullOrEmpty(id) && !(string.IsNullOrEmpty(Application.companyName) && string.IsNullOrEmpty(Application.productName)))
                {
                    id = Application.companyName + "." + Application.productName;
                }

                return id ?? string.Empty;
            }
        }

        //== 해석한 앱 식별자가 비면 모든 매니페스트가 AppIdMismatch 로 거부되므로 한 번 알립니다.
        internal static void WarnIfEmptyAppId(string id)
        {
            if (!string.IsNullOrEmpty(id) || _warnedEmptyAppId)
            {
                return;
            }

            _warnedEmptyAppId = true;
            Cocoa.Lib.Util.Log.Warning("[Patch] 앱 식별자(AppId)가 비어 있어 모든 매니페스트를 AppIdMismatch 로 거부합니다. PatchClientOptions.AppId 와 PatchBootOptions.AppId 를 같은 값으로 정하세요.");
        }

        //== 메인 스레드에서 앱 정보와 캐시 루트를 미리 읽어 저장해 둡니다(뒤에서 다른 스레드가 읽어도 되게). 실패해도 첫 사용 때 다시 시도합니다.
        //== 가장 이른 시점(SubsystemRegistration)에 먼저 비웁니다. 도메인 리로드 없이 Play 하면 지난 Play(또는 Player Settings 를 바꾸기 전)의 값이 남기 때문입니다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Prime()
        {
            _appVersion = null;
            _appId = null;
            _warnedEmptyAppId = false;
            try
            {
                _ = DefaultAppVersion;
                _ = DefaultAppId;
                _ = PatchFiles.DefaultRoot;
            }
            catch (Exception)
            {
                //== 첫 사용 때 다시 읽습니다.
            }
        }

        //== 테스트가 기본값으로 되돌립니다.
        internal static void ResetForTests()
        {
            Channel = "live";
            Keys = null;
            ExpiryGraceDays = 30;
            CacheRoot = null;
            UtcNow = null;
            AppVersion = null;
            AppId = null;
            _appVersion = null;
            _appId = null;
            _warnedEmptyAppId = false;
        }
    }
}
