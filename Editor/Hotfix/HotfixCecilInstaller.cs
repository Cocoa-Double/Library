using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// IL 주입기에 필요한 Mono.Cecil 패키지(com.unity.nuget.mono-cecil)를 설치하는 메뉴입니다. 이 패키지는 CocoaLib 의 필수 의존성이 아니라서
    /// 핫픽스를 쓰는 프로젝트만 설치합니다. 설치되면 정의 기호 COCOALIB_CECIL 이 켜지고 주입기·패치 빌더 어셈블리(CocoaLib.Hotfix.Editor.Cecil)가 컴파일됩니다.
    /// </summary>
    /// <remarks>
    /// UnityEditor.PackageManager.Client.Add 는 비동기 요청을 돌려주므로 EditorApplication.update 에서 끝날 때까지 지켜봅니다. 설치가 끝나면 Unity 가 스크립트를 다시 컴파일합니다.
    /// </remarks>
    public static class HotfixCecilInstaller
    {
        #region Constants

        public const string PackageName = "com.unity.nuget.mono-cecil";

        /// <summary>설치하는 버전. asmdef 의 versionDefines(COCOALIB_CECIL) 최소 버전과 같습니다.</summary>
        public const string PackageVersion = "1.11.4";
        private const string MenuPath = HotfixSettings.MenuRoot + "Mono.Cecil 설치";

        #endregion

        #region Static Fields

        private static AddRequest _request;

        #endregion

        #region Properties

        /// <summary>Mono.Cecil 이 설치돼 주입기가 컴파일됐는지.</summary>
        public static bool IsInstalled
        {
            get
            {
#if COCOALIB_CECIL
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>설치 요청이 진행 중인지.</summary>
        public static bool IsInstalling
        {
            get { return _request != null; }
        }

        #endregion

        #region Menu Items

        [MenuItem(MenuPath, false, 300)]
        public static void Install()
        {
            if (IsInstalled || _request != null)
            {
                return;
            }

            //== 버전을 정해 설치합니다. 버전 없이 받으면 asmdef 의 최소 버전(versionDefines)보다 낮은 판이 깔려 정의 기호가 켜지지 않을 수 있습니다.
            _request = Client.Add(PackageName + "@" + PackageVersion);
            EditorApplication.update += Poll;
            Debug.Log($"[Hotfix] {PackageName}@{PackageVersion} 설치를 요청했습니다.");
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateInstall()
        {
            return !IsInstalled && _request == null && !EditorApplication.isCompiling;
        }

        #endregion

        #region Private Helpers

        private static void Poll()
        {
            if (_request == null || !_request.IsCompleted)
            {
                return;
            }

            if (_request.Status == StatusCode.Success)
            {
                Debug.Log($"[Hotfix] {_request.Result.name} {_request.Result.version} 를 설치했습니다. 스크립트를 다시 컴파일한 뒤 주입기가 켜집니다.");
            }
            else
            {
                Debug.LogError($"[Hotfix] {PackageName} 설치 실패: {_request.Error?.message}");
            }

            _request = null;
            EditorApplication.update -= Poll;
        }

        #endregion
    }
}
