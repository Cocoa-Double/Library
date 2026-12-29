using System;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// IL2CPP 코드 핫픽스에 필요한 HybridCLR 패키지(com.code-philosophy.hybridclr)를 검증한 버전으로 설치하는 메뉴입니다. CocoaLib 의 필수 의존성이 아니라서
    /// IL2CPP 로 코드 핫픽스를 쓰는 프로젝트만 설치합니다.
    /// </summary>
    /// <remarks>
    /// <para>설치되면 정의 기호 COCOALIB_HYBRIDCLR 이 켜지고 런타임 실행기(CocoaLib.Hotfix.HybridCLR)와 에디터 연동(CocoaLib.Hotfix.Editor.HybridCLR)이 컴파일됩니다.</para>
    /// <para>패키지 설치만으로는 끝나지 않습니다. HybridCLR 는 Unity 의 libil2cpp 를 바꿔 쓰므로 메뉴 HybridCLR/Installer... 에서 Install 을 한 번 눌러야 하고,
    /// 패키지를 올린 뒤에도 다시 눌러야 합니다(안 하면 HybridCLR 의 빌드 검사가 빌드를 멈춤). 설치가 끝나면 그 창을 열어 줍니다.</para>
    /// <para>git URL 로 받으므로 git 이 PATH 에 있어야 합니다. 버전은 <see cref="PackageVersion"/> 한 곳에서 정하고, asmdef 의 versionDefines 범위 [10.0.0,11.0.0) 와 맞춥니다.</para>
    /// <para>설치가 끝나면 스크립트를 다시 컴파일하며 도메인이 다시 읽혀 진행 중이던 다이얼로그·콜백이 사라질 수 있습니다. 그래서 SessionState 에 "안내 대기" 표시를 남기고,
    /// 다시 읽힌 뒤(이 클래스의 [InitializeOnLoad]) 패키지와 HybridCLR/Installer... 메뉴가 생겼으면 안내 다이얼로그를 띄웁니다.</para>
    /// </remarks>
    [InitializeOnLoad]
    public static class HotfixHybridClrInstaller
    {
        #region Constants

        public const string PackageName = "com.code-philosophy.hybridclr";

        /// <summary>검증한 HybridCLR 버전(git 태그 v + 이 값). asmdef 의 versionDefines(COCOALIB_HYBRIDCLR) 최소 버전과 같습니다.</summary>
        public const string PackageVersion = "10.0.0";

        /// <summary>설치 URL.</summary>
        public const string PackageUrl = "https://github.com/focus-creative-games/hybridclr_unity.git#v" + PackageVersion;

        /// <summary>HybridCLR 의 libil2cpp 설치 창 메뉴.</summary>
        public const string InstallerMenu = "HybridCLR/Installer...";

        private const string MenuPath = HotfixSettings.MenuRoot + "HybridCLR 설치 (IL2CPP 핫픽스)";
        private const string PendingKey = "CocoaLib.Hotfix.HybridClrInstallPending";
        private const double PendingSeconds = 120d;

        #endregion

        #region Static Fields

        private static AddRequest _request;

        //== 이 도메인에서 설치를 마쳤는지(옛 도메인 표시)와 그 시각.
        private static bool _installedFromThisDomain;
        private static DateTime _pendingSince;

        #endregion

        #region Constructors

        static HotfixHybridClrInstaller()
        {
            //== 설치 뒤 도메인이 다시 읽혔으면 안내를 이어 갑니다.
            if (SessionState.GetBool(PendingKey, false))
            {
                EditorApplication.delayCall += ContinuePending;
            }
        }

        #endregion

        #region Properties

        /// <summary>설치 요청이 진행 중인지.</summary>
        public static bool IsInstalling
        {
            get { return _request != null; }
        }

        #endregion

        #region Menu Items

        [MenuItem(MenuPath, false, 301)]
        public static void Install()
        {
            if (HotfixHybridClr.IsPackageInstalled)
            {
                //== 이미 있으면 libil2cpp 설치 창만 엽니다(패키지를 올린 뒤에도 다시 Install 해야 함).
                OpenInstallerWindow();
                return;
            }

            if (_request != null)
            {
                return;
            }

            _request = Client.Add(PackageUrl);
            EditorApplication.update += Poll;
            Debug.Log($"[Hotfix] {PackageName} {PackageVersion} 설치를 요청했습니다({PackageUrl}).");
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateInstall()
        {
            return _request == null && !EditorApplication.isCompiling;
        }

        #endregion

        #region Public API

        /// <summary>HybridCLR 의 Installer 창을 엽니다(패키지가 없으면 false).</summary>
        public static bool OpenInstallerWindow()
        {
            if (EditorApplication.ExecuteMenuItem(InstallerMenu))
            {
                return true;
            }

            Debug.LogWarning($"[Hotfix] 메뉴 {InstallerMenu} 를 찾지 못했습니다. 스크립트 컴파일이 끝난 뒤 직접 여세요.");
            return false;
        }

        #endregion

        #region Private Helpers

        //== 패키지가 컴파일돼 Installer 메뉴가 생겼으면 안내하고 표시를 지웁니다. 아직이면(컴파일 중) 조금 뒤 다시 봅니다.
        private static void ContinuePending()
        {
            if (!SessionState.GetBool(PendingKey, false))
            {
                return;
            }

            //== 컴파일 중이면 끝날 때(도메인 다시 읽기 → 정적 생성자)까지 기다립니다.
            if (EditorApplication.isCompiling)
            {
                EditorApplication.delayCall += ContinuePending;
                return;
            }

            if (!HotfixHybridClr.IsPackageInstalled)
            {
                //== 설치를 요청한 옛 도메인은 패키지가 컴파일되지 않은 도메인이라 IsPackageInstalled 가 언제나 false 입니다. 이 도메인에서는 표시를 지우지 않고
                //== 다시 읽힐 때까지(최대 PendingSeconds) 기다리기만 합니다. 표시는 다시 읽힌 새 도메인(정적 생성자)이 이어받습니다.
                if (_installedFromThisDomain)
                {
                    if ((DateTime.UtcNow - _pendingSince).TotalSeconds < PendingSeconds)
                    {
                        EditorApplication.delayCall += ContinuePending;
                    }

                    return;
                }

                //== 다시 읽힌 새 도메인인데도 패키지가 없으면(설치 뒤 컴파일 실패 등) 표시를 지우고 알립니다.
                SessionState.EraseBool(PendingKey);
                Debug.LogWarning($"[Hotfix] HybridCLR 패키지가 컴파일되지 않았습니다. 콘솔 오류를 확인하고, 컴파일이 끝나면 메뉴 {InstallerMenu} 에서 Install 을 누르세요.");
                return;
            }

            SessionState.EraseBool(PendingKey);
            if (EditorUtility.DisplayDialog("HybridCLR", "HybridCLR 패키지를 설치했습니다. IL2CPP 에서 패치를 실행하려면 libil2cpp 도 설치해야 합니다.\n\n"
                                                         + "지금 HybridCLR/Installer... 창을 열까요? 창에서 Install 을 누르세요.", "열기", "나중에"))
            {
                OpenInstallerWindow();
            }
        }

        private static void Poll()
        {
            if (_request == null || !_request.IsCompleted)
            {
                return;
            }

            if (_request.Status == StatusCode.Success)
            {
                Debug.Log($"[Hotfix] {_request.Result.name} {_request.Result.version} 를 설치했습니다. 스크립트를 다시 컴파일한 뒤 메뉴 {InstallerMenu} 에서 Install 을 누르세요.");

                //== 곧 도메인이 다시 읽혀 이 콜백이 사라질 수 있어, 표시를 남기고 다시 읽힌 뒤 안내합니다(리로드가 없으면 아래 delayCall 이 바로 안내).
                SessionState.SetBool(PendingKey, true);
                _installedFromThisDomain = true;
                _pendingSince = DateTime.UtcNow;
                EditorApplication.delayCall += ContinuePending;
            }
            else
            {
                Debug.LogError($"[Hotfix] {PackageName} 설치 실패(git 이 PATH 에 있는지 확인): {_request.Error?.message}");
            }

            _request = null;
            EditorApplication.update -= Poll;
        }

        #endregion
    }
}
